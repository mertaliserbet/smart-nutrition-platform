"""Fast tests with hand-authored tokens/fakes; these are NOT real OCR evidence."""

from contextlib import contextmanager
from decimal import Decimal
import hashlib
from io import BytesIO
import json
import logging
from pathlib import Path
import struct
import sys
import tempfile
import threading
import unittest
import zlib

from fastapi.testclient import TestClient
from PIL import Image, ImageDraw, ImageFont

from lab_ocr_service.geometry import anchor, inverse, point, prepare, rotation
from lab_ocr_service.integrity import verify_models, verify_u9
from lab_ocr_service.pipeline import open_image
from lab_ocr_service.policy import ExtractionError, MAX_BYTES, Options
from lab_ocr_service.runner import DockerRunner, ROOT
from lab_ocr_service.service import create_app
from lab_ocr_service.u9_adapter import rows_from_ocr
from .fixtures import FONT, LABELS, ORDER, ROWS, WIDTHS, encoded, image

sys.path.insert(0, str(ROOT.parent / "lab-pdf-parser"))


def hand_tokens(rows=None, order=ORDER):
    # Expectations come from drawing inputs and font metrics, not OCR output.
    rows = rows if rows is not None else ROWS
    positions, x = {}, 50
    for key in order:
        positions[key] = x
        x += WIDTHS[key]
    drawing = ImageDraw.Draw(Image.new("RGB", (1800, 1000)))
    font = ImageFont.truetype(str(FONT), 28)
    tokens = []

    def add(x, y, text):
        left, top, right, bottom = drawing.textbbox((x, y), text, font=font)
        polygon = [[left, top], [right, top], [right, bottom], [left, bottom]]
        tokens.append({"index": len(tokens), "text": text, "score": .99,
                       "workingBox": [left, top, right, bottom],
                       "sourceAnchor": {"pageNumber": 7, "bbox": [left / 1800, top / 1000, right / 1800, bottom / 1000]},
                       "workingPolygon": polygon})

    add(50, 55, "Sayı biçimi: virgül")
    for key in order:
        add(positions[key], 165, LABELS[key])
    for i, row in enumerate(rows):
        for key in order:
            value = row.get(key)
            if value:
                for part, line in enumerate(value.split("\n")):
                    add(positions[key], 275 + i * 110 + part * 32 + row.get("shift_y", {}).get(key, 0), line)
    return tokens


class AdapterUnitTests(unittest.TestCase):
    def test_u9_rules_original_boxes_and_multiline_are_reused(self):
        from decimal import Decimal
        tokens = hand_tokens()
        rows, warnings = rows_from_ocr(tokens, (1800, 1000), 7)
        self.assertEqual(5, len(rows))
        self.assertEqual(Decimal(0), rows[0].value)
        self.assertEqual((Decimal(".10"), "less_than"), (rows[1].value, rows[1].comparator))
        self.assertEqual("Çok satırlı\nölçüm adı", rows[1].testName)
        self.assertEqual("Negatif", rows[2].rawValue)
        self.assertIsNone(rows[2].value)
        self.assertEqual(Decimal("1.25e-3"), rows[3].value)
        self.assertIsNone(rows[4].value)
        for row in rows:
            self.assertEqual(("ocr", "pending_review", "unknown"), (row.source, row.reviewStatus, row.flag))
            self.assertIsNone(row.unit)
            for evidence in row.sourceAnchors:
                self.assertEqual(7, evidence["pageNumber"])
                self.assertIn(evidence, [t["sourceAnchor"] for t in tokens])

    def test_shifted_value_is_unassociated(self):
        inputs = [{**ROWS[0], "rawValue": "777", "shift_y": {"rawValue": 50}}, {**ROWS[0], "testCode": "B02", "rawValue": "8"}]
        rows, warnings = rows_from_ocr(hand_tokens(inputs), (1800, 1000), 7)
        self.assertIsNone(rows[0].value)
        self.assertEqual("8", rows[1].rawValue)
        self.assertIn("unreliable_row_alignment", warnings)

    def test_unknown_header_is_not_fuzzily_corrected(self):
        tokens = hand_tokens()
        next(t for t in tokens if t["text"] == "Sonuç")["text"] = "Bilinmeyen"
        rows, warnings = rows_from_ocr(tokens, (1800, 1000), 7)
        self.assertEqual([], rows)
        self.assertIn("unsupported_document_layout", warnings)

    def test_low_confidence_clears_only_dependent_semantic_fields(self):
        tokens = hand_tokens([ROWS[0]])
        next(t for t in tokens if t["text"] == "0")["score"] = .4
        rows, warnings = rows_from_ocr(tokens, (1800, 1000), 7)
        self.assertEqual("0", rows[0].rawValue)
        self.assertIsNone(rows[0].value)
        self.assertEqual("2026-11-29", rows[0].sourceDate)
        self.assertEqual((Decimal(-1), Decimal(2)), (rows[0].referenceLow, rows[0].referenceHigh))
        self.assertIn("low_ocr_confidence", rows[0].warnings)

    def test_permuted_columns(self):
        order = ["dateRaw", "testName", "testCode", "rawReference", "rawValue", "rawUnit", "sourceFlag"]
        rows, _ = rows_from_ocr(hand_tokens(order=order), (1800, 1000), 7)
        self.assertEqual([r["testName"] for r in ROWS], [r.testName for r in rows])

    def test_weak_reference_preserves_value_and_original_reference_evidence(self):
        tokens = hand_tokens([ROWS[0]])
        next(t for t in tokens if t["text"] == ROWS[0]["rawReference"])["score"] = .4
        rows, _ = rows_from_ocr(tokens, (1800, 1000), 7)
        self.assertEqual(Decimal(0), rows[0].value)
        self.assertEqual(ROWS[0]["rawReference"], rows[0].rawReference)
        self.assertIsNone(rows[0].referenceLow)
        self.assertIsNone(rows[0].referenceHigh)
        self.assertIn("low_ocr_confidence", rows[0].warnings)

    def test_multiline_date_does_not_split_multiline_test_name(self):
        inputs = [{**ROWS[1], "dateRaw": "29.11.2026\n14:58:00"}]
        rows, _ = rows_from_ocr(hand_tokens(inputs), (1800, 1000), 7)
        self.assertEqual(1, len(rows))
        self.assertEqual(ROWS[1]["testName"], rows[0].testName)
        self.assertEqual(Decimal(".10"), rows[0].value)
        self.assertEqual("29.11.2026 14:58:00", rows[0].dateRaw)

    def test_tall_reference_box_is_not_a_new_name_row(self):
        tokens = hand_tokens([ROWS[1]])
        reference = next(t for t in tokens if t["text"] == ROWS[1]["rawReference"])
        reference["workingBox"][3] += 32
        rows, _ = rows_from_ocr(tokens, (1800, 1000), 7)
        self.assertEqual(1, len(rows))
        self.assertEqual(ROWS[1]["testName"], rows[0].testName)

    def test_compact_missing_result_row_is_not_merged_into_previous_name(self):
        inputs = [ROWS[0], {"testName": "Sentetik eksik sonuç"}, {**ROWS[0], "rawValue": "8"}]
        tokens = hand_tokens(inputs)
        for token in tokens:
            y = token["workingBox"][1]
            if y >= 275:
                row = int((y - 275) // 110)
                token["workingBox"][1] -= row * 70
                token["workingBox"][3] -= row * 70
        rows, _ = rows_from_ocr(tokens, (1800, 1000), 7)
        self.assertEqual(3, len(rows))
        self.assertEqual("Sentetik eksik sonuç", rows[1].testName)
        self.assertIsNone(rows[1].rawValue)
        self.assertEqual("8", rows[2].rawValue)

    def test_multiline_header_requires_explicit_unit_suffix_and_keeps_strong_reference(self):
        from copy import deepcopy
        tokens = hand_tokens([ROWS[0]], order=["dateRaw", "testName", "rawValue", "rawUnit", "rawReference"])
        for original, prefix, suffix in (("Birim", "Sonuç", "B Birimi"), ("Referans", "Referans", "Deeri")):
            token = next(t for t in tokens if t["text"] == original)
            token["text"] = prefix
            tail = deepcopy(token); tail["index"] = len(tokens); tail["text"] = suffix; tail["score"] = .7
            for at in (1, 3):
                token["workingBox"][at] -= 16
                tail["workingBox"][at] += 16
            tokens.append(tail)
        rows, warnings = rows_from_ocr(tokens, (1800, 1000), 7)
        self.assertEqual(1, len(rows))
        self.assertEqual(Decimal(0), rows[0].value)
        self.assertEqual((Decimal(-1), Decimal(2)), (rows[0].referenceLow, rows[0].referenceHigh))
        self.assertIn("low_ocr_confidence", warnings)
        next(t for t in tokens if t["text"] == "B Birimi")["text"] = "B Bilinmeyen"
        rows, warnings = rows_from_ocr(tokens, (1800, 1000), 7)
        self.assertEqual([], rows)
        self.assertIn("unsupported_document_layout", warnings)

    def test_dated_panel_labels_are_not_emitted_as_missing_analytes(self):
        for name in ("Tam Kan (Hemogram)", "İdrar tetkiki (sentetik panel)"):
            with self.subTest(name=name):
                panel = {"testName": name, "dateRaw": "29.11.2026"}
                rows, _ = rows_from_ocr(hand_tokens([panel, ROWS[0]], order=["dateRaw", "testName", "rawValue", "rawUnit", "rawReference"]), (1800, 1000), 7)
                self.assertEqual(1, len(rows))
                self.assertEqual(ROWS[0]["testName"], rows[0].testName)

    def test_box_overlapping_two_rows_is_never_reused(self):
        tokens = hand_tokens([{**ROWS[0], "rawValue": "777"}, {**ROWS[0], "testCode": "B02", "rawValue": "8"}])
        first = next(t for t in tokens if t["text"] == "777")
        second = next(t for t in tokens if t["text"] == "8")
        first["workingBox"][3] = second["workingBox"][3]
        rows, warnings = rows_from_ocr(tokens, (1800, 1000), 7)
        self.assertIsNone(rows[0].value)
        self.assertEqual("8", rows[1].rawValue)
        self.assertIn("unreliable_row_alignment", warnings)

    def test_late_weak_header_does_not_discard_previous_table(self):
        first = hand_tokens([ROWS[0]])
        later = hand_tokens([{**ROWS[0], "testCode": "B02", "rawValue": "8"}])[1:]
        for t in later:
            t["index"] += len(first)
            t["workingBox"][1] += 400
            t["workingBox"][3] += 400
            t["sourceAnchor"]["bbox"][1] += .4
            t["sourceAnchor"]["bbox"][3] += .4
            if t["text"] == "Sonuç":
                t["score"] = .4
        rows, warnings = rows_from_ocr(first + later, (1800, 1000), 7)
        self.assertEqual(1, len(rows))
        self.assertEqual(Decimal(0), rows[0].value)
        self.assertIn("low_ocr_confidence", warnings)

    def test_uncertain_header_is_not_used_to_assign_fields(self):
        tokens = hand_tokens()
        next(t for t in tokens if t["text"] == "Sonuç")["score"] = .4
        rows, warnings = rows_from_ocr(tokens, (1800, 1000), 7)
        self.assertEqual([], rows)
        self.assertIn("low_ocr_confidence", warnings)

    def test_uncertain_locale_does_not_authorize_decimal_guessing(self):
        tokens = hand_tokens([ROWS[1]])
        tokens[0]["score"] = .4
        rows, warnings = rows_from_ocr(tokens, (1800, 1000), 7)
        self.assertEqual("<0,10", rows[0].rawValue)
        self.assertIsNone(rows[0].value)
        self.assertIn("decimal_context_missing", rows[0].warnings)

    def test_rotated_rows_follow_corrected_reading_order(self):
        from unittest.mock import patch
        from lab_ocr_service.pipeline import extract_document
        from .fixtures import encoded, image
        tokens = hand_tokens()

        class FakeEngine:
            load_seconds = 0

            def predict(self, picture):
                return [{"text": t["text"], "polygon": t["workingPolygon"], "score": .99} for t in tokens]

        import importlib.metadata
        real_version = importlib.metadata.version
        with patch("importlib.metadata.version", side_effect=lambda p: "unit-fake" if p in ("paddleocr", "paddlepaddle") else real_version(p)):
            result = extract_document(encoded(image(rotation=90)), Options(rotation=90), {"modelVersion": "unit-fake"}, FakeEngine)
        self.assertEqual([r["testCode"] for r in ROWS], [r["testCode"] for r in result["results"]])


class IntegrityGeometryUnitTests(unittest.TestCase):
    def test_small_preview_is_enlarged_with_exact_original_coordinate_map(self):
        with Image.new("RGB", (350, 300), "white") as source:
            working, matrix = prepare(source, Options())
            try:
                self.assertEqual((1400, 1200), working.size)
                self.assertEqual([100, 50], point(matrix, 400, 200))
                mapped, clipped = anchor([[40, 40], [400, 40], [400, 200], [40, 200]], matrix, source.size, 7)
                self.assertFalse(clipped)
                self.assertEqual(7, mapped["pageNumber"])
                self.assertAlmostEqual(100 / 350, mapped["bbox"][2])
                self.assertAlmostEqual(50 / 300, mapped["bbox"][3])
            finally:
                working.close()

    def test_known_right_angle_mapping(self):
        matrix, size = rotation(100, 200, 90)
        self.assertEqual((200, 100), size)
        self.assertEqual([20, 90], point(matrix, 10, 20))
        original, clipped = anchor([[20, 90], [40, 90], [40, 70], [20, 70]], inverse(matrix), (100, 200), 2)
        self.assertEqual({"pageNumber": 2, "bbox": [.1, .1, .3, .2]}, original)
        self.assertFalse(clipped)

    def test_unsupported_technical_options(self):
        for data in ({"path": "private.pdf"}, {"url": "https://example.test"}, {"rotation": 45}, {"rotation": True}, {"deskew": 9}, {"deskew": float("nan")}, {"jwt": "synthetic"}):
            with self.assertRaises(ExtractionError):
                Options.parse(data)

    def test_render_pixel_budget_accounts_for_rotation_expansion(self):
        with Image.new("RGB", (2000, 2000), "white") as source:
            with self.assertRaisesRegex(ExtractionError, "^render_limit_exceeded$"):
                prepare(source, Options(deskew=8))

    def test_model_missing_and_wrong_hash_fail_closed(self):
        with tempfile.TemporaryDirectory(dir=ROOT / ".work") as directory:
            base = Path(directory)
            models = []
            for name in ("PP-OCRv5_mobile_det", "latin_PP-OCRv5_mobile_rec"):
                target = base / name
                target.mkdir()
                (target / "inference.json").write_bytes(b"synthetic-hash-unit-fixture")
                models.append({"name": name, "files": {"inference.json": hashlib.sha256(b"synthetic-hash-unit-fixture").hexdigest()}})
            lock = base / "lock.json"
            lock.write_text(json.dumps({"models": models}))
            verify_models(base, lock)
            (base / models[0]["name"] / "inference.json").write_bytes(b"modified")
            with self.assertRaisesRegex(ExtractionError, "^model_hash_mismatch$"):
                verify_models(base, lock)
            (base / models[0]["name"] / "inference.json").unlink()
            with self.assertRaisesRegex(ExtractionError, "^model_missing$"):
                verify_models(base, lock)

    def test_u9_actual_dependency_hash(self):
        verify_u9(ROOT.parent / "lab-pdf-parser", ROOT / "u9.lock.json")
        with tempfile.TemporaryDirectory(dir=ROOT / ".work") as directory:
            test_lock = Path(directory) / "lock.json"
            record = json.loads((ROOT / "u9.lock.json").read_bytes())
            key = next(iter(record["files"]))
            record["files"][key] = "0" * 64
            test_lock.write_text(json.dumps(record))
            with self.assertRaisesRegex(ExtractionError, "^source_dependency_mismatch$"):
                verify_u9(ROOT.parent / "lab-pdf-parser", test_lock)

    def test_image_content_pixel_gate_and_exif_display(self):
        for raw in (b"not-a-pdf", b"\xff\xd8\xffcorrupt", b"\x89PNG\r\n\x1a\ncorrupt"):
            with self.assertRaisesRegex(ExtractionError, "^invalid_document$"):
                open_image(raw)
        header = struct.pack(">IIBBBBB", 8001, 5000, 8, 2, 0, 0, 0)
        png = b"\x89PNG\r\n\x1a\n" + struct.pack(">I", len(header)) + b"IHDR" + header + struct.pack(">I", zlib.crc32(b"IHDR" + header))
        for kind, content in ((b"IDAT", zlib.compress(b"")), (b"IEND", b"")):
            png += struct.pack(">I", len(content)) + kind + content + struct.pack(">I", zlib.crc32(kind + content))
        with self.assertRaisesRegex(ExtractionError, "^pixel_limit_exceeded$"):
            open_image(png)
        data = BytesIO()
        exif = Image.Exif()
        exif[274], exif[270] = 6, "SYNTHETIC_EXIF_DO_NOT_LOG"
        Image.new("RGB", (40, 80), "white").save(data, "JPEG", exif=exif)
        displayed, _ = open_image(data.getvalue())
        self.assertEqual((80, 40), displayed.size)
        displayed.close()
        exif[274] = 9
        invalid = BytesIO()
        Image.new("RGB", (40, 80), "white").save(invalid, "JPEG", exif=exif)
        with self.assertRaisesRegex(ExtractionError, "^unsupported_transform$"):
            open_image(invalid.getvalue())
        transparent = BytesIO()
        Image.new("RGBA", (40, 80), (0, 0, 0, 0)).save(transparent, "PNG")
        displayed, _ = open_image(transparent.getvalue())
        self.assertEqual((255, 255, 255), displayed.getpixel((0, 0)))
        self.assertFalse(displayed.info)
        displayed.close()

    def test_capacity_lock_released_after_error(self):
        first, second = DockerRunner(), DockerRunner()
        with first.reserve():
            with self.assertRaisesRegex(ExtractionError, "^capacity_exceeded$"):
                with second.reserve():
                    self.fail("unbounded_capacity")
        with second.reserve():
            pass


class FakeRunner:
    def __init__(self):
        self.active = False
        self.failure = None

    @contextmanager
    def reserve(self):
        if self.active:
            raise ExtractionError("capacity_exceeded")
        self.active = True
        try:
            yield
        finally:
            self.active = False

    def ready(self):
        if self.failure:
            raise self.failure

    def run_reserved(self, data, options, cancel):
        if self.failure:
            raise self.failure
        return {"coverage": "none", "results": [], "pages": [], "warnings": ["unit_fake_no_ocr"]}


class ServiceUnitTests(unittest.TestCase):
    def setUp(self):
        self.runner = FakeRunner()
        self.key = "a" * 64
        self.client = TestClient(create_app(self.runner, self.key), client=("127.0.0.1", 5050))
        self.headers = {"x-service-key": self.key, "content-type": "image/png"}

    def test_identity_precedes_body_and_readiness(self):
        for headers in ({}, {"x-service-key": "wrong"}, [("x-service-key", self.key), ("x-service-key", self.key)]):
            self.assertEqual(401, self.client.get("/internal/ready", headers=headers).status_code)
        self.assertEqual(200, self.client.get("/internal/ready", headers={"x-service-key": self.key}).status_code)
        self.assertFalse(self.runner.active)

    def test_private_network_requires_real_tls_not_forwarded_headers(self):
        app = create_app(self.runner, self.key)
        for peer, url, status in (("10.1.0.2", "http://local", 403), ("10.1.0.2", "https://local", 200), ("8.8.8.8", "https://local", 403)):
            client = TestClient(app, client=(peer, 10), base_url=url)
            self.assertEqual(status, client.get("/internal/ready", headers={"x-service-key": self.key, "x-forwarded-proto": "https"}).status_code)

    def test_no_jwt_filename_path_url_or_unvalidated_option_transport(self):
        for extra in ({"authorization": "Bearer SYNTHETIC_JWT"}, {"content-disposition": 'attachment; filename="SYNTHETIC_NAME"'}):
            result = self.client.post("/internal/extractions", content=b"\x89PNG\r\n\x1a\n", headers={**self.headers, **extra})
            self.assertEqual(400, result.status_code)
        for query in ("path=private.pdf", "url=https://example.test", "rotation=45", "rotation=0&rotation=90", "deskew=nan"):
            self.assertEqual(400, self.client.post("/internal/extractions?" + query, content=b"x", headers=self.headers).status_code)

    def test_mime_size_and_safe_error_responses(self):
        self.assertEqual(415, self.client.post("/internal/extractions", json={}, headers={"x-service-key": self.key}).status_code)
        self.assertEqual(422, self.client.post("/internal/extractions", content=b"bad", headers=self.headers).status_code)
        self.assertEqual(413, self.client.post("/internal/extractions", content=b"", headers={**self.headers, "content-length": str(MAX_BYTES + 1)}).status_code)
        self.runner.failure = ExtractionError("SYNTHETIC_SENSITIVE_EXCEPTION_AND_PATH")
        result = self.client.post("/internal/extractions", content=b"\x89PNG\r\n\x1a\n", headers=self.headers)
        self.assertEqual({"errorCode": "internal_error"}, result.json())
        self.assertEqual("no-store", result.headers["cache-control"])
        self.assertFalse(self.runner.active)
        result = self.client.get("/internal/ready", headers={"x-service-key": self.key})
        self.assertEqual({"ready": False, "errorCode": "ocr_unavailable"}, result.json())

    def test_capacity_and_no_public_application_routes(self):
        self.runner.active = True
        self.assertEqual(429, self.client.post("/internal/extractions", content=b"\x89PNG\r\n\x1a\n", headers=self.headers).status_code)
        self.runner.active = False
        for path in ("/api/v1/lab-reports", "/docs", "/openapi.json"):
            self.assertEqual(404, self.client.get(path, headers={"x-service-key": self.key}).status_code)


if __name__ == "__main__":
    unittest.main()
