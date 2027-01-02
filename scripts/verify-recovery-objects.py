"""Compare the verified DMS recovery archive with its database and live MinIO objects."""
import argparse
import json
import subprocess
import sys
import zipfile
from pathlib import Path
from urllib.parse import quote


def verify(archive, database):
    prefix = ["docker", "compose", "exec", "-T"]
    db_keys = subprocess.run(
        [*prefix, "postgres", "sh", "-c",
         'exec psql -XAtq -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$1" '
         '-c "SELECT coalesce(json_agg(s3_object_key), json_build_array()) FROM dms_document_versions"',
         "sh", database],
        capture_output=True, text=True, check=True,
    )
    with zipfile.ZipFile(archive) as backup:
        manifest = json.loads(backup.read("manifest.json"))
        if manifest.get("format") != "dms-recovery-v1":
            raise ValueError("Unknown archive format")
        objects = manifest["objects"]
        keys = {item["key"] for item in objects}
        versions = json.loads(db_keys.stdout)
        if not versions or not objects or len(keys) != len(objects) or set(versions) - keys:
            raise ValueError("Recovery archive does not cover every document version or has duplicate object keys")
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
    print(f"Verified {len(versions)} document version references and all {len(objects)} stored objects.")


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
