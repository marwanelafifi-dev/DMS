"""Compare the verified DMS recovery archive with its database and live MinIO objects."""
import argparse
import json
import subprocess
import sys
import zipfile
from collections import Counter
from pathlib import Path
from urllib.parse import quote


# DeleteHistoricalVersion can remove an unshared file while keeping the version row.
# Check current pointers across all documents, including documents in the recycle bin.
VERSION_QUERY = """
SELECT json_build_array(v.s3_object_key, CASE
    WHEN EXISTS (SELECT 1 FROM dms_documents d WHERE d.current_version_id = v.version_id)
        THEN 'current'
    WHEN v.deleted_at IS NULL THEN 'retained'
    WHEN EXISTS (SELECT 1 FROM dms_approval_documents a WHERE a.version_id = v.version_id)
      OR EXISTS (SELECT 1 FROM dms_ocr_indexes o WHERE o.version_id = v.version_id)
      OR EXISTS (SELECT 1 FROM dms_esignatures e WHERE e.version_id = v.version_id)
      OR EXISTS (SELECT 1 FROM dms_evidence_version_cycle_assignments c WHERE c.version_id = v.version_id)
        THEN 'evidence'
    ELSE 'deleted'
END)
FROM dms_document_versions v
"""


def verify(archive, database):
    prefix = ["docker", "compose", "exec", "-T"]
    db_rows = subprocess.run(
        [*prefix, "postgres", "sh", "-c",
         'exec psql -XAtq -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$1"',
         "sh", database],
        input=VERSION_QUERY, capture_output=True, text=True, check=True,
    )
    with zipfile.ZipFile(archive) as backup:
        manifest = json.loads(backup.read("manifest.json"))
        if manifest.get("format") != "dms-recovery-v1":
            raise ValueError("Unknown archive format")
        objects = manifest["objects"]
        keys = {item["key"] for item in objects}
        versions = [json.loads(line) for line in db_rows.stdout.splitlines()]
        if not versions or not objects:
            raise ValueError(f"Empty recovery inventory: {len(versions)} version rows and {len(objects)} manifest entries")
        if len(keys) != len(objects):
            raise ValueError("Duplicate object keys in recovery manifest")
        members = Counter(backup.namelist())
        if any(members["objects/" + key] != 1 for key in keys):
            raise ValueError("A manifest object has a missing or duplicate ZIP entry")
        missing = Counter(status for key, status in versions if key not in keys)
        omitted = missing.pop("deleted", 0)
        if missing:
            counts = ", ".join(f"{status}: {count}" for status, count in sorted(missing.items()))
            raise ValueError(f"Required version files absent from the manifest ({counts})")
        print(f"Manifest covers {len(versions) - omitted} of {len(versions)} version rows; "
              f"{omitted} deleted historical rows have no archived file.", flush=True)
        for n, item in enumerate(objects, 1):
            key = item["key"]
            url = "http://127.0.0.1:9000/dms-documents/" + quote(key, safe="/")
            with backup.open("objects/" + key) as expected:
                with subprocess.Popen(
                    [*prefix, "minio", "sh", "-c",
                     'exec curl --fail --silent --show-error --path-as-is --max-time 600 '
                     '--aws-sigv4 aws:amz:us-east-1:s3 --user "$MINIO_ROOT_USER:$MINIO_ROOT_PASSWORD" "$1"',
                     "sh", url], stdout=subprocess.PIPE) as request:
                    total = 0
                    try:
                        while True:
                            chunk = expected.read(1024 * 1024)
                            if chunk != request.stdout.read(len(chunk)):
                                raise ValueError(f"Stored bytes differ for archive object {n}")
                            if not chunk:
                                break
                            total += len(chunk)
                        if request.stdout.read(1) or request.wait() or total != item["sizeBytes"]:
                            raise ValueError(f"Size or retrieval failed for archive object {n}")
                    finally:
                        request.stdout.close()
                        if request.poll() is None:
                            request.terminate()
            if n % 50 == 0:
                print(f"Verified {n} of {len(objects)} objects", flush=True)
    print(f"Verified all {len(objects)} archived objects byte-for-byte against MinIO.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("database")
    args = parser.parse_args()
    try:
        verify(args.archive, args.database)
    except (OSError, ValueError, KeyError, zipfile.BadZipFile, subprocess.SubprocessError) as error:
        print(f"Recovery verification failed: {error}", file=sys.stderr)
        sys.exit(1)
