import importlib
import os
import sys
import tempfile
import threading
import time
import unittest
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from unittest.mock import ANY, patch
from uuid import uuid4

from fastapi.testclient import TestClient


class _RecordingConverter:
    def __init__(self, markdown: str) -> None:
        self.markdown = markdown
        self.converted_path: Path | None = None
        self.file_existed_during_conversion = False

    def __call__(self, source: str | Path) -> str:
        self.converted_path = Path(source)
        self.file_existed_during_conversion = self.converted_path.exists()
        return self.markdown


class _FakeLibreOfficeProcess:
    def __init__(self, command, **_kwargs) -> None:
        output_directory = Path(command[command.index("--outdir") + 1])
        source_path = Path(command[-1])
        (output_directory / f"{source_path.stem}.pdf").write_bytes(
            b"%PDF-1.7\nknown cached preview\n%%EOF\n"
        )
        self.pid = 12345
        self.returncode = 0

    def communicate(self, timeout=None):
        return "converted", ""

    def wait(self) -> None:
        return None


class _SlowFakeLibreOfficeProcess(_FakeLibreOfficeProcess):
    def communicate(self, timeout=None):
        time.sleep(0.2)
        return super().communicate(timeout)


class DocumentParsingApiTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.temp_directory = tempfile.TemporaryDirectory()
        cls.database_path = Path(cls.temp_directory.name) / "test-dms.db"
        cls.preview_cache_path = Path(cls.temp_directory.name) / "preview-cache"
        os.environ["DMS_DB_PATH"] = str(cls.database_path)
        os.environ["DMS_PREVIEW_CACHE_DIR"] = str(cls.preview_cache_path)

        service_root = str(Path(__file__).resolve().parents[1])
        if service_root not in sys.path:
            sys.path.insert(0, service_root)

        cls.main = importlib.import_module("main")
        cls.client = TestClient(cls.main.app)

    @classmethod
    def tearDownClass(cls) -> None:
        cls.temp_directory.cleanup()
        os.environ.pop("DMS_DB_PATH", None)
        os.environ.pop("DMS_PREVIEW_CACHE_DIR", None)

    def setUp(self) -> None:
        convert_text = self.main.convert_text
        self.addCleanup(setattr, self.main, "convert_text", convert_text)

    def test_text_conversion_enforces_byte_and_concurrency_limits(self) -> None:
        files = {"file": ("normal.txt", b"hello world", "text/plain")}
        with patch.object(self.main, "MAX_FILE_BYTES", 4):
            self.assertEqual(self.client.post("/api/documents/convert", files=files).status_code, 413)
        self.main._docling_slots.acquire()
        try:
            self.assertEqual(self.client.post("/api/documents/convert", files=files).status_code, 503)
        finally:
            self.main._docling_slots.release()

    def test_indexing_requires_file_identity(self) -> None:
        response = self.client.post("/api/documents/upload", files={"file": ("sample.txt", b"hello", "text/plain")})
        self.assertEqual(response.status_code, 422)

    def test_failed_index_replacement_preserves_previous_version(self) -> None:
        ids = {"document_id": str(uuid4()), "version_id": str(uuid4())}
        files = {"file": ("sample.txt", b"hello", "text/plain")}
        self.main.convert_text = _RecordingConverter("current text")
        self.assertEqual(self.client.post("/api/documents/upload", files=files, data=ids).status_code, 200)
        self.main.convert_text = _RecordingConverter("next version text " * 32_000)
        with patch.object(self.main, "INDEX_MAX_BYTES", 4096):
            response = self.client.post("/api/documents/upload", files=files, data={**ids, "version_id": str(uuid4())})
        self.assertEqual(response.status_code, 507)
        current = self.client.get(f"/api/documents/by-document/{ids['document_id']}").json()
        self.assertEqual(current["version_id"], ids["version_id"])
        self.assertEqual(current["content"], "current text")

    def test_upload_converts_to_markdown_and_removes_the_temporary_file(self) -> None:
        converter = _RecordingConverter("# Parsed policy\n\nLocal document content.")
        self.main.convert_text = converter

        response = self.client.post(
            "/api/documents/upload",
            data={"document_id": str(uuid4()), "version_id": str(uuid4())},
            files={"file": ("quality-policy.pdf", b"%PDF-local-test", "application/pdf")},
        )

        self.assertEqual(response.status_code, 200)
        payload = response.json()
        self.assertIsInstance(payload["id"], int)
        self.assertEqual(payload["filename"], "quality-policy.pdf")
        self.assertEqual(payload["content"], "# Parsed policy\n\nLocal document content.")
        self.assertTrue(converter.file_existed_during_conversion)
        self.assertEqual(converter.converted_path.suffix, ".pdf")
        self.assertFalse(converter.converted_path.exists())

    def test_upload_removes_the_temporary_file_when_copying_fails(self) -> None:
        created_path: Path | None = None
        named_temporary_file = self.main.tempfile.NamedTemporaryFile

        def record_temporary_file(*args, **kwargs):
            nonlocal created_path
            temporary_file = named_temporary_file(*args, **kwargs)
            created_path = Path(temporary_file.name)
            return temporary_file

        with (
            patch.object(
                self.main.tempfile,
                "NamedTemporaryFile",
                side_effect=record_temporary_file,
            ),
            patch.object(
                self.main.shutil,
                "copyfileobj",
                side_effect=OSError("copy failed"),
            ),
        ):
            response = self.client.post(
                "/api/documents/upload",
                data={"document_id": str(uuid4()), "version_id": str(uuid4())},
                files={"file": ("broken.pdf", b"%PDF-broken", "application/pdf")},
            )

        self.assertEqual(response.status_code, 500)
        self.assertIsNotNone(created_path)
        self.assertFalse(created_path.exists())

    def test_search_returns_documents_matching_parsed_content(self) -> None:
        self.main.convert_text = _RecordingConverter(
            "# Calibration record\n\nUnique local torque verification phrase."
        )
        upload_response = self.client.post(
            "/api/documents/upload",
            data={"document_id": str(uuid4()), "version_id": str(uuid4())},
            files={"file": ("calibration-record.docx", b"local-docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")},
        )
        uploaded = upload_response.json()

        response = self.client.get(
            "/api/documents/search",
            params={"q": "TORQUE verification"},
        )

        self.assertEqual(response.status_code, 200)
        self.assertEqual(
            response.json(),
            [
                {
                    "id": uploaded["id"],
                    "document_id": uploaded["document_id"],
                    "version_id": uploaded["version_id"],
                    "filename": "calibration-record.docx",
                    "content": "# Calibration record\n\nUnique local torque verification phrase.",
                    "created_at": ANY,
                    "rank": ANY,
                }
            ],
        )

    def test_search_ranks_filename_matches_above_content_only_matches(self) -> None:
        self.main.convert_text = _RecordingConverter(
            "Unrelated administrative note with no relevant zqrelevance keyword at all."
        )
        self.client.post(
            "/api/documents/upload",
            data={"document_id": str(uuid4()), "version_id": str(uuid4())},
            files={"file": ("zqrelevance-spec.docx", b"a", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")},
        )

        self.main.convert_text = _RecordingConverter(
            "Detailed zqrelevance calibration verification procedure described here."
        )
        self.client.post(
            "/api/documents/upload",
            data={"document_id": str(uuid4()), "version_id": str(uuid4())},
            files={"file": ("meeting-notes.docx", b"b", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")},
        )

        response = self.client.get("/api/documents/search", params={"q": "zqrelevance"})

        self.assertEqual(response.status_code, 200)
        results = response.json()
        self.assertEqual(len(results), 2)
        self.assertEqual(results[0]["filename"], "zqrelevance-spec.docx")
        self.assertEqual(results[1]["filename"], "meeting-notes.docx")
        self.assertGreater(results[0]["rank"], results[1]["rank"])

    def test_search_deduplicates_to_the_newest_row_per_document(self) -> None:
        self.main.convert_text = _RecordingConverter("Old zzyzxaudit finding text.")
        self.client.post(
            "/api/documents/upload",
            files={"file": ("audit-v1.docx", b"a", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")},
            data={"document_id": "9c3a76da-15a0-4c2a-99bc-4ad79ed58f4d", "version_id": str(uuid4())},
        )

        self.main.convert_text = _RecordingConverter("Current zzyzxaudit finding text, refreshed.")
        latest = self.client.post(
            "/api/documents/upload",
            files={"file": ("audit-v2.docx", b"b", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")},
            data={"document_id": "9c3a76da-15a0-4c2a-99bc-4ad79ed58f4d", "version_id": str(uuid4())},
        )

        response = self.client.get("/api/documents/search", params={"q": "zzyzxaudit"})

        self.assertEqual(response.status_code, 200)
        matches = [item for item in response.json() if item["document_id"] == "9c3a76da-15a0-4c2a-99bc-4ad79ed58f4d"]
        self.assertEqual(len(matches), 1)
        self.assertEqual(matches[0]["id"], latest.json()["id"])
        self.assertEqual(matches[0]["content"], "Current zzyzxaudit finding text, refreshed.")

    def test_search_falls_back_to_substring_matching_when_fts5_is_unavailable(self) -> None:
        self.main.convert_text = _RecordingConverter("Contains the zqfallback marker phrase.")
        self.client.post(
            "/api/documents/upload",
            data={"document_id": str(uuid4()), "version_id": str(uuid4())},
            files={"file": ("fallback-check.docx", b"a", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")},
        )

        original_fts5_available = self.main.FTS5_AVAILABLE
        self.main.FTS5_AVAILABLE = False
        try:
            response = self.client.get("/api/documents/search", params={"q": "zqfallback"})
        finally:
            self.main.FTS5_AVAILABLE = original_fts5_available

        self.assertEqual(response.status_code, 200)
        results = response.json()
        self.assertEqual(len(results), 1)
        self.assertEqual(results[0]["filename"], "fallback-check.docx")
        self.assertIsNone(results[0]["rank"])

    def test_document_lookup_returns_only_the_newest_exact_document_index(self) -> None:
        self.main.convert_text = _RecordingConverter("# First indexed version")
        first = self.client.post(
            "/api/documents/upload",
            files={"file": ("incident-plan-v1.docx", b"first", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")},
            data={"document_id": "5025ac4f-b8cb-4417-9b64-5bbdee0c27bf", "version_id": str(uuid4())},
        )
        self.assertEqual(first.status_code, 200)

        self.main.convert_text = _RecordingConverter("# Current incident response plan")
        latest = self.client.post(
            "/api/documents/upload",
            files={"file": ("incident-plan-v2.docx", b"second", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")},
            data={"document_id": "5025ac4f-b8cb-4417-9b64-5bbdee0c27bf", "version_id": str(uuid4())},
        )
        self.assertEqual(latest.status_code, 200)

        response = self.client.get("/api/documents/by-document/5025ac4f-b8cb-4417-9b64-5bbdee0c27bf")

        self.assertEqual(response.status_code, 200)
        self.assertEqual(response.json()["id"], latest.json()["id"])
        self.assertEqual(response.json()["content"], "# Current incident response plan")
        self.assertEqual(
            self.client.get("/api/documents/by-document/not-authorized-or-missing").status_code,
            404,
        )

    def test_index_inventory_tracks_the_newest_dms_version(self) -> None:
        self.main.convert_text = _RecordingConverter("# Version-aware OCR")
        response = self.client.post(
            "/api/documents/upload",
            files={"file": ("version-aware.docx", b"versioned", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")},
            data={"document_id": "65bf7ecd-47bf-4e37-8b80-0b2ad0f2340b", "version_id": "4f190af3-e1e7-4ac8-99b1-cfacd3390fdc"},
        )
        self.assertEqual(response.status_code, 200)
        inventory = self.client.get("/api/documents/index-inventory")
        self.assertEqual(inventory.status_code, 200)
        self.assertIn(
            {"document_id": "65bf7ecd-47bf-4e37-8b80-0b2ad0f2340b", "version_id": "4f190af3-e1e7-4ac8-99b1-cfacd3390fdc"},
            inventory.json(),
        )

    def test_delete_removes_only_the_requested_document_index(self) -> None:
        self.main.convert_text = _RecordingConverter("# Indexed content\n\nUnique purge phrase.")
        first = self.client.post(
            "/api/documents/upload",
            files={"file": ("first.docx", b"first", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")},
            data={"document_id": "084c2198-aa86-4dbd-a0ee-d8bd9f3db18c", "version_id": str(uuid4())},
        )
        second = self.client.post(
            "/api/documents/upload",
            files={"file": ("second.docx", b"second", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")},
            data={"document_id": "10391033-eba2-4a28-b2b5-a44e477a5162", "version_id": str(uuid4())},
        )
        self.assertEqual(first.status_code, 200)
        self.assertEqual(second.status_code, 200)

        response = self.client.delete("/api/documents/084c2198-aa86-4dbd-a0ee-d8bd9f3db18c")

        self.assertEqual(response.status_code, 200)
        self.assertEqual(response.json(), {"success": True, "deleted": 1})
        remaining = self.client.get(
            "/api/documents/search",
            params={"q": "Unique purge phrase"},
        ).json()
        self.assertEqual([item["document_id"] for item in remaining], ["10391033-eba2-4a28-b2b5-a44e477a5162"])

    def test_convert_returns_markdown_without_adding_a_search_record(self) -> None:
        self.main.convert_text = _RecordingConverter(
            "# Preview only\n\nThis conversion must not be indexed."
        )

        response = self.client.post(
            "/api/documents/convert",
            files={
                "file": (
                    "preview-only.pptx",
                    b"local-pptx",
                    "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                )
            },
        )

        self.assertEqual(response.status_code, 200)
        self.assertEqual(
            response.json(),
            {
                "filename": "preview-only.pptx",
                "content": "# Preview only\n\nThis conversion must not be indexed.",
            },
        )
        search_response = self.client.get(
            "/api/documents/search",
            params={"q": "must not be indexed"},
        )
        self.assertEqual(search_response.status_code, 200)
        self.assertEqual(search_response.json(), [])

    def test_pdf_conversion_reuses_a_cached_preview_for_identical_content(self) -> None:
        files = {
            "file": (
                "macro-report.docm",
                b"same-macro-enabled-word-content",
                "application/vnd.ms-word.document.macroenabled.12",
            )
        }

        with patch.object(self.main.subprocess, "Popen", _FakeLibreOfficeProcess):
            first_response = self.client.post("/api/documents/convert-to-pdf", files=files)
            second_response = self.client.post("/api/documents/convert-to-pdf", files=files)

        self.assertEqual(first_response.status_code, 200)
        self.assertEqual(second_response.status_code, 200)
        self.assertEqual(
            first_response.content,
            b"%PDF-1.7\nknown cached preview\n%%EOF\n",
        )
        self.assertEqual(second_response.content, first_response.content)
        self.assertEqual(first_response.headers["x-preview-cache"], "MISS")
        self.assertEqual(second_response.headers["x-preview-cache"], "HIT")

    def test_concurrent_pdf_requests_share_one_conversion(self) -> None:
        request_start = threading.Barrier(2)

        def request_preview():
            request_start.wait()
            with TestClient(self.main.app) as client:
                return client.post(
                    "/api/documents/convert-to-pdf",
                    files={
                        "file": (
                            "concurrent-macro-report.docm",
                            b"unique-concurrent-macro-enabled-word-content",
                            "application/vnd.ms-word.document.macroenabled.12",
                        )
                    },
                )

        with (
            patch.object(self.main.subprocess, "Popen", _SlowFakeLibreOfficeProcess),
            ThreadPoolExecutor(max_workers=2) as executor,
        ):
            responses = list(executor.map(lambda _index: request_preview(), range(2)))

        self.assertTrue(all(response.status_code == 200 for response in responses))
        self.assertEqual(responses[0].content, responses[1].content)
        self.assertEqual(
            sorted(response.headers["x-preview-cache"] for response in responses),
            ["HIT", "MISS"],
        )

    def test_private_worker_has_no_cross_origin_browser_gateway(self) -> None:
        response = self.client.options(
            "/api/documents/upload",
            headers={
                "Origin": "http://127.0.0.1:5173",
                "Access-Control-Request-Method": "POST",
            },
        )

        self.assertEqual(response.status_code, 405)
        self.assertNotIn("access-control-allow-origin", response.headers)


if __name__ == "__main__":
    unittest.main()
