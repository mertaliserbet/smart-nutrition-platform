"""Real models required. Run: .venv/Scripts/python -B -m tests.run_real.

This is deliberately separate from fast unit/fake tests. Missing models fail.
Only technical counts/metrics are printed; evidence JSON stays in ignored .work.
Default pass criteria cover execution, expected coverage/count, original anchors
and draft safety. Recognition errors remain explicit measurements; --strict-text
additionally requires zero raw-field text errors. Neither mode accepts a result
on behalf of an expert or claims general OCR accuracy.
"""

import argparse
import hashlib
import json
from pathlib import Path
import time

from lab_ocr_service.integrity import verify_models
from lab_ocr_service.policy import ExtractionError
from lab_ocr_service.runner import DockerRunner, ROOT
from .real_cases import cases, check_code_anchors, metrics


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--case", action="append")
    parser.add_argument("--strict-text", action="store_true", help="Also require zero measured raw-field OCR errors")
    options = parser.parse_args()
    runner = DockerRunner()
    model_lock = verify_models(ROOT / ".models", ROOT / "models.lock.json")
    runner.ready()
    output = ROOT / ".work" / "real"
    output.mkdir(exist_ok=True)
    report = []
    for case in cases():
        if options.case and case.name not in options.case:
            continue
        began = time.monotonic()
        try:
            result = runner.extract(case.data, case.options)
            (output / (case.name + ".json")).write_bytes(json.dumps(result, ensure_ascii=True).encode())
            measured = metrics(case, result)
            measured["expectedCoverage"] = case.coverage
            measured["inputSha256"] = hashlib.sha256(case.data).hexdigest()
            measured["modelVersion"] = model_lock["modelVersion"]
            measured["passed"] = (len(result["results"]) == len(case.expected) and
                                  (case.coverage is None and result["coverage"] != "complete" or case.coverage == result["coverage"]))
            measured["recognitionExact"] = measured["exactFields"] == measured["expectedFields"]
            measured["sourceAnchorsCorrect"] = check_code_anchors(case, result)
            measured["passed"] = measured["passed"] and measured["sourceAnchorsCorrect"]
            if case.name == "text_only_pdf":
                measured["passed"] = measured["passed"] and result["metrics"]["ocrPages"] == 0 and all(r["source"] == "pdf_text" for r in result["results"])
            if case.name == "mixed_pdf":
                measured["passed"] = measured["passed"] and sum(r["source"] == "pdf_text" for r in result["results"]) == 1
            for row in result["results"]:
                measured["passed"] = measured["passed"] and row["reviewStatus"] == "pending_review" and row["flag"] == "unknown" and bool(row["sourceAnchors"])
            measured["evidenceChecksPassed"] = measured["passed"]
            if options.strict_text:
                measured["passed"] = measured["passed"] and measured["recognitionExact"]
            print(json.dumps(measured, ensure_ascii=True), flush=True)
            report.append(measured)
        except ExtractionError as exc:
            measured = {"case": case.name, "passed": False, "errorCode": str(exc), "elapsedSeconds": round(time.monotonic() - began, 3)}
            report.append(measured)
            print(json.dumps(measured), flush=True)
    path = output / ("report-selected.json" if options.case else "report.json")
    path.write_bytes((json.dumps(report, indent=2) + "\n").encode())
    return int(not report or any(not r["passed"] for r in report))


if __name__ == "__main__":
    raise SystemExit(main())
