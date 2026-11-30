"""Synthetic, local resource measurements: python -B -m tests.benchmark."""

import json

from lab_pdf_parser import parse_pdf
from .fixtures import PERMUTED, build, record


def main():
    rows = [record(f"T{i}", name="Sentetik ölçüm", value="1,25") for i in range(12)]
    cases = {"one_page": build({"ruled": True, "rows": rows}),
             "twenty_pages": build(*({"order": PERMUTED, "rows": rows} for _ in range(20))),
             "mixed": build({"rows": rows}, {"kind": "raster"}, {"kind": "mixed"})}
    measurements = []
    for name, data in cases.items():
        outcome = parse_pdf(data)
        measurements.append({"case": name, "inputBytes": len(data), "errorCode": outcome.error_code,
                             "coverage": outcome.extraction.coverage if outcome.extraction else None,
                             "rows": len(outcome.extraction.results) if outcome.extraction else 0,
                             **outcome.metrics})
    print(json.dumps(measurements, indent=2))
    return int(any(m["errorCode"] for m in measurements))


if __name__ == "__main__":
    raise SystemExit(main())
