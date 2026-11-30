"""Local binary stdin runner: python -B extract.py [--rotation 90] [--deskew -3]."""

import argparse
import json
import sys

from lab_ocr_service.policy import ERROR_CODES, ExtractionError, MAX_BYTES, Options
from lab_ocr_service.runner import DockerRunner


class TechnicalParser(argparse.ArgumentParser):
    def error(self, message):
        raise ExtractionError("invalid_options")


def main():
    try:
        parser = TechnicalParser()
        parser.add_argument("--rotation", type=int, default=0)
        parser.add_argument("--deskew", type=float, default=0)
        args = parser.parse_args()
        options = Options.parse(vars(args))
        result = DockerRunner().extract(sys.stdin.buffer.read(MAX_BYTES + 1), options)
        sys.stdout.buffer.write(json.dumps(result, ensure_ascii=True, separators=(",", ":")).encode())
        return {"complete": 0, "partial": 2, "none": 1}[result["coverage"]]
    except (Exception, KeyboardInterrupt) as exc:
        code = "processing_cancelled" if isinstance(exc, KeyboardInterrupt) else str(exc) if isinstance(exc, ExtractionError) and str(exc) in ERROR_CODES else "internal_error"
        sys.stdout.buffer.write(json.dumps({"errorCode": code}).encode())
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
