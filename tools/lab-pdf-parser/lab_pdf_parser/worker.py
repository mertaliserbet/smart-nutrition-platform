"""Private subprocess protocol; invoked only by the byte-only runner."""

import contextlib
import logging
import os
from pathlib import Path
import sys

# -I excludes caller Python paths; add only this trusted package root.
sys.path.insert(0, str(Path(__file__).resolve().parent.parent))


def prohibit_external_io(event, args):
    if event.startswith(("socket.", "subprocess.", "urllib.", "http.client.")) or event in ("os.system", "os.posix_spawn", "os.spawn", "os.exec"):
        raise PermissionError("external_io_disabled")
    if event == "open":
        path, mode, flags = args
        if isinstance(mode, str) and any(x in mode for x in "wax+") or flags & (os.O_WRONLY | os.O_RDWR | os.O_CREAT | os.O_TRUNC):
            raise PermissionError("filesystem_write_disabled")


def main():
    logging.disable(logging.CRITICAL)
    with open(os.devnull, "w") as sink, contextlib.redirect_stdout(sink), contextlib.redirect_stderr(sink):
        try:
            from lab_pdf_parser.limits import posix_limits
            memory, cpu, pages, max_bytes = map(int, sys.argv[1:])
            posix_limits(memory, cpu)
            sys.addaudithook(prohibit_external_io)
            from lab_pdf_parser.extract import ParseFailure, extract
            from lab_pdf_parser.models import encode
            from pdfminer.pdfdocument import PDFEncryptionError
            data = sys.stdin.buffer.read(max_bytes + 1)
            if len(data) > max_bytes:
                output = b'{"errorCode":"invalid_document"}'
            else:
                try:
                    output = encode(extract(data, pages))
                except ParseFailure as exc:
                    import json
                    output = json.dumps({"errorCode": str(exc)}).encode()
                except PDFEncryptionError:
                    output = b'{"errorCode":"encrypted_document"}'
        except MemoryError:
            output = b'{"errorCode":"memory_limit_exceeded"}'
        except Exception:
            output = b'{"errorCode":"invalid_document"}'
    sys.stdout.buffer.write(output)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
