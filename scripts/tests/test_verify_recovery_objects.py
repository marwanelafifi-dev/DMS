import importlib.util
import io
import json
import sqlite3
import subprocess
import sys
import tempfile
import unittest
import zipfile
from contextlib import redirect_stdout
from pathlib import Path
from unittest.mock import patch


script = Path(__file__).resolve().parents[1] / "verify-recovery-objects.py"
spec = importlib.util.spec_from_file_location("recovery_objects", script)
verifier = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verifier)


class RecoveryObjectTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.archive = Path(directory.name) / "recovery.zip"
        with zipfile.ZipFile(self.archive, "w") as archive:
            archive.writestr("objects/current", b"abc")
            archive.writestr("manifest.json", json.dumps({
                "format": "dms-recovery-v1", "objects": [{"key": "current", "sizeBytes": 3}],
            }))
        self.db = sqlite3.connect(":memory:")
        self.addCleanup(self.db.close)
        self.db.create_function("json_build_array", -1, lambda *values: json.dumps(values))
        self.db.executescript("""
            CREATE TABLE dms_document_versions(version_id INTEGER, s3_object_key TEXT, deleted_at TEXT);
            CREATE TABLE dms_documents(current_version_id INTEGER);
            CREATE TABLE dms_approval_documents(version_id INTEGER);
            CREATE TABLE dms_ocr_indexes(version_id INTEGER);
            CREATE TABLE dms_esignatures(version_id INTEGER);
            CREATE TABLE dms_evidence_version_cycle_assignments(version_id INTEGER);
            INSERT INTO dms_documents VALUES (1);
            INSERT INTO dms_document_versions VALUES (1, 'current', NULL), (2, 'old', '2026-12-31');
        """)

    def verify(self, live=b"abc"):
        def query(args, *, input, **kwargs):
            rows = self.db.execute(input)
            return subprocess.CompletedProcess(args, 0, stdout="\n".join(row[0] for row in rows))

        popen = subprocess.Popen
        def fetch(args, **kwargs):
            self.assertTrue(args[-1].endswith("/current"))
            return popen([sys.executable, "-c", f"import sys; sys.stdout.buffer.write({live!r})"], **kwargs)

        with patch.object(subprocess, "run", query), patch.object(subprocess, "Popen", fetch):
            with redirect_stdout(io.StringIO()) as output:
                verifier.verify(self.archive, "check")
            return output.getvalue()

    def test_only_deleted_history_can_be_absent(self):
        self.assertIn("Verified all 1 archived objects", self.verify())
        self.db.execute("INSERT INTO dms_documents VALUES (2)")
        with self.assertRaisesRegex(ValueError, "current: 1"):
            self.verify()

    def test_retained_history_and_each_evidence_reference_require_bytes(self):
        self.db.execute("UPDATE dms_document_versions SET deleted_at=NULL WHERE version_id=2")
        with self.assertRaisesRegex(ValueError, "retained: 1"):
            self.verify()
        self.db.execute("UPDATE dms_document_versions SET deleted_at='2026-12-31' WHERE version_id=2")
        for table in ("dms_approval_documents", "dms_ocr_indexes", "dms_esignatures",
                      "dms_evidence_version_cycle_assignments"):
            with self.subTest(table=table):
                self.db.execute(f"INSERT INTO {table} VALUES (2)")
                with self.assertRaisesRegex(ValueError, "evidence: 1"):
                    self.verify()
                self.db.execute(f"DELETE FROM {table}")

    def test_different_live_bytes_still_block_recovery(self):
        with self.assertRaisesRegex(ValueError, "Stored bytes differ"):
            self.verify(b"abd")
