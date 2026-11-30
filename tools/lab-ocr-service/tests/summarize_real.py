"""Evaluate saved REAL evidence; does not rerun OCR or fabricate missing results."""

from dataclasses import replace
import hashlib
import json

from lab_ocr_service.runner import ROOT
from .real_cases import cases, check_code_anchors, metrics


def main():
    root = ROOT / ".work" / "real"
    observations = []
    fields = correct = edits = characters = ocr_rows = 0
    for case in cases():
        result = json.loads((root / (case.name + ".json")).read_bytes())
        measured = metrics(case, result)
        measured["sourceAnchorsCorrect"] = check_code_anchors(case, result)
        measured["recognitionExact"] = measured["exactFields"] == measured["expectedFields"]
        measured["inputSha256"] = hashlib.sha256(case.data).hexdigest()
        measured["modelVersion"] = result["modelVersion"]
        measured["structureCorrect"] = len(result["results"]) == len(case.expected) and (case.coverage == result["coverage"] if case.coverage else result["coverage"] != "complete")
        observations.append(measured)
        # Exclude the repeated 20-page LOAD test and authored native PDF-text rows
        # from OCR accuracy denominators. Their own observations remain visible.
        if case.name in ("scanned_pdf_twenty_pages", "text_only_pdf"):
            continue
        prefix = 1 if case.name == "mixed_pdf" else 0
        ocr_case = replace(case, expected=case.expected[prefix:])
        ocr_result = {**result, "results": result["results"][prefix:]}
        scored = metrics(ocr_case, ocr_result)
        fields += scored["expectedFields"]
        correct += scored["exactFields"]
        edits += scored["characterEdits"]
        characters += scored["expectedCharacters"]
        ocr_rows += len(ocr_case.expected)
    summary = {"definitions": {"fieldAccuracy": "Position-indexed equality of seven authored raw fields including explicit nulls; no fuzzy matching",
                                "cer": "Sum of per-field Levenshtein edits divided by non-null authored raw-field characters; not whole-document OCR CER",
                                "excludedFromAccuracy": "Repeated twenty-page load case and native PDF-text rows",
                                "evidenceChecks": "Expected row count/coverage and independent source-coordinate drawing bounds; does not assert clinical or zero-error recognition"},
               "documents": len(observations), "ocrRowsInAccuracySet": ocr_rows, "exactOcrRawFields": correct,
               "expectedOcrRawFields": fields, "characterEdits": edits, "expectedOcrCharacters": characters,
               "fieldCer": edits / characters if characters else None,
               "allEvidenceChecksPassed": all(m["structureCorrect"] and m["sourceAnchorsCorrect"] for m in observations),
               "observations": observations}
    (root / "summary.json").write_bytes((json.dumps(summary, indent=2) + "\n").encode())
    print(json.dumps({k: v for k, v in summary.items() if k not in ("definitions", "observations")}))
    return int(not summary["allEvidenceChecksPassed"])


if __name__ == "__main__":
    raise SystemExit(main())
