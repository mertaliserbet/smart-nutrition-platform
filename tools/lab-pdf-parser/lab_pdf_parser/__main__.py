"""Local use: python -m lab_pdf_parser < synthetic.pdf (binary stdin only)."""

import sys

from .models import encode
from .runner import parse_pdf


def main():
    if len(sys.argv) != 1:
        sys.stdout.buffer.write(b'{"errorCode":"invalid_input"}')
        return 2
    try:
        result = parse_pdf(sys.stdin.buffer.read(20 * 1024 * 1024 + 1))
        sys.stdout.buffer.write(encode(result))
        if result.extraction is not None:
            return {"complete": 0, "partial": 2, "none": 1}[result.extraction.coverage]
        return 1
    except (Exception, KeyboardInterrupt):
        sys.stdout.buffer.write(b'{"errorCode":"processing_cancelled"}')
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
