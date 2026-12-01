"""Opt-in real engine checks with independent synthetic ground truth.

Run: python -B -m tests.test_clinical_ocr --output <repository/output/report.json>
Real patient inputs are never accepted by this benchmark.
"""
import argparse
from decimal import Decimal
from io import BytesIO
import json
import os
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT.parent / "lab-pdf-parser" / "tests"))
from clinical_fixtures import clinical_pdf, ROWS
from lab_ocr_service.runner import DockerRunner


def evaluate(result, expected):
    rows = result["results"]
    expected_by_name = {" ".join(row[0].split()): row for row in expected}
    fields = {key: {"correct": 0, "missing": 0, "wrong": 0} for key in ("value", "rawUnit", "referenceLow", "referenceHigh")}
    matched = set()
    mismatches = []
    for row in rows:
        name = " ".join((row.get("testName") or "").split())
        if name not in expected_by_name or name in matched:
            mismatches.append({"kind": "unmatched_or_duplicate_name", "syntheticName": name})
            continue
        matched.add(name)
        _, raw, unit, reference, flag = expected_by_name[name]
        numeric = None if raw in (None, "Negatif", "2,670") else Decimal(raw.lstrip("<").replace(",", "."))
        low = high = None
        if reference and " - " in reference:
            low, high = [Decimal(n.replace(",", ".")) for n in reference.split(" - ")]
        wanted = {"value": numeric, "rawUnit": unit, "referenceLow": low, "referenceHigh": high}
        for field, value in wanted.items():
            actual = row.get(field)
            if field != "rawUnit" and actual is not None:
                actual = Decimal(actual)
            outcome = "correct" if actual == value else "missing" if actual is None else "wrong"
            fields[field][outcome] += 1
            if outcome == "wrong":
                mismatches.append({"kind": "wrong_field", "syntheticName": name, "field": field, "expected": str(value), "actual": str(actual)})
    return {"expectedRows": len(expected), "extractedRows": len(rows), "exactNameMatches": len(matched),
            "unmatchedNames": len(rows) - len(matched), "rowRecall": len(matched) / len(expected),
            "allFieldsExact": len(matched) == len(expected) and len(rows) == len(expected) and all(f["missing"] == 0 and f["wrong"] == 0 for f in fields.values()),
            "fields": fields, "mismatches": mismatches,
            "coverage": result["coverage"], "warnings": result.get("warnings", []),
            "hostWallSeconds": result["metrics"].get("hostWallSeconds"),
            "parserVersion": result["parserVersion"], "modelVersion": result["modelVersion"]}


def raster_pdf(style, holdout=False, colored=False):
    import pypdfium2 as pdfium
    with pdfium.PdfDocument(clinical_pdf(style, holdout=holdout, colored=colored)) as document:
        # Both pages of a holdout are passed as a raster PDF to exercise actual
        # OCR pagination; no precomputed OCR boxes or transcript enters the worker.
        from reportlab.lib.utils import ImageReader
        from reportlab.pdfgen import canvas
        buffer = BytesIO()
        target = canvas.Canvas(buffer, invariant=1)
        for page in document:
            with page.render(scale=1.7).to_pil() as picture:
                target.setPageSize((picture.width, picture.height))
                target.drawImage(ImageReader(picture), 0, 0, width=picture.width, height=picture.height)
                target.showPage()
        target.save()
    return buffer.getvalue()


def run_case(runner, style, holdout, colored=False):
    before = set(runner.work.iterdir())
    result = runner.extract(raster_pdf(style, holdout, colored))
    summary = {"style": style, "holdout": holdout, "coloredHeader": colored, **evaluate(result, ROWS)}
    summary["temporaryFilesCleaned"] = set(runner.work.iterdir()) == before
    return summary


@unittest.skipUnless(os.environ.get("SMART_NUTRITION_REAL_OCR") == "1", "Opt-in real local OCR benchmark")
class ClinicalRealOcrTests(unittest.TestCase):
    def test_layouts_and_independent_variants(self):
        runner = DockerRunner()
        for style in ("enabiz", "plain", "grouped"):
            for holdout in (False, True):
                with self.subTest(style=style, holdout=holdout):
                    result = run_case(runner, style, holdout)
                    print(json.dumps(result, ensure_ascii=True), flush=True)
                    self.assertEqual(len(ROWS), result["exactNameMatches"])
                    self.assertEqual(0, result["unmatchedNames"])
                    self.assertEqual(0, sum(f["wrong"] for f in result["fields"].values()))
                    self.assertTrue(result["temporaryFilesCleaned"])


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--holdout", action="store_true")
    parser.add_argument("--colored", action="store_true")
    parser.add_argument("--style", choices=["enabiz", "plain", "grouped"])
    parser.add_argument("--output")
    args = parser.parse_args()
    runner = DockerRunner()
    results = []
    for style in ([args.style] if args.style else ["enabiz", "plain", "grouped"]):
        print(json.dumps({"started": style, "holdout": args.holdout}), flush=True)
        result = run_case(runner, style, args.holdout, args.colored)
        results.append(result)
        print(json.dumps(result, ensure_ascii=True), flush=True)
    if args.output:
        destination = Path(args.output).resolve()
        repository_output = ROOT.parent.parent / "output"
        if not destination.is_relative_to(repository_output.resolve()):
            raise ValueError("Benchmark report must stay inside repository/output")
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_text(json.dumps(results, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return 0 if all(r["allFieldsExact"] and not r["mismatches"] and r["temporaryFilesCleaned"] for r in results) else 1


if __name__ == "__main__":
    raise SystemExit(main())
