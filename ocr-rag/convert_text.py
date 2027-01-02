"""Run one Docling conversion in a disposable process with a bounded result."""
import sys
from pathlib import Path

from docling.document_converter import DocumentConverter


def main() -> int:
    source, destination = map(Path, sys.argv[1:3])
    max_bytes, max_pages, max_output = map(int, sys.argv[3:])
    result = DocumentConverter().convert(source, max_file_size=max_bytes, max_num_pages=max_pages)
    output = result.document.export_to_markdown().encode("utf-8")
    if len(output) > max_output:
        return 2
    destination.write_bytes(output)
    return 0


if __name__ == "__main__":
    sys.exit(main())
