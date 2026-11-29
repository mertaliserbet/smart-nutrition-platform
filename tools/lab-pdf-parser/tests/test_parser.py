from dataclasses import asdict
from decimal import Decimal
import unittest

from lab_pdf_parser import parse_pdf
from .fixtures import PERMUTED, STANDARD, build, record


class ParserTests(unittest.TestCase):
    def parse(self, *specs, **kwargs):
        result = parse_pdf(build(*specs, **kwargs))
        self.assertIsNone(result.error_code, result.error_code)
        self.assertIsNotNone(result.extraction)
        return result.extraction

    def test_ruled_unruled_permuted_and_turkish(self):
        for ruled in (True, False):
            for order in (None, PERMUTED):
                with self.subTest(ruled=ruled, order=order):
                    spec = {"ruled": ruled}
                    if order:
                        spec["order"] = order
                    extracted = self.parse(spec)
                    self.assertEqual("complete", extracted.coverage)
                    row, = extracted.results
                    self.assertEqual(("T1", "Şeker ölçümü", "0", Decimal("0"), "equal", "mg/dL", "-1 - 2", "L"),
                                     (row.testCode, row.testName, row.rawValue, row.value, row.comparator, row.rawUnit, row.rawReference, row.sourceFlag))
                    self.assertEqual((Decimal(-1), Decimal(2)), (row.referenceLow, row.referenceHigh))
                    self.assertIsNone(row.unit)
                    self.assertEqual(("unknown", "pdf_text", "pending_review"), (row.flag, row.source, row.reviewStatus))

    def test_multiline_repeated_headers_and_page_order(self):
        for ruled in (True, False):
            spec = {"ruled": ruled, "repeat": [1], "rows": [record(name="İki satırlı\nölçüm adı"), record("T2", value="2")]}
            out = self.parse(spec, {"order": PERMUTED, "rows": [record("T3")]})
            self.assertEqual([0, 1, 2], [r.position for r in out.results])
            self.assertEqual(["T1", "T2", "T3"], [r.testCode for r in out.results])
            self.assertEqual("İki satırlı\nölçüm adı", out.results[0].testName)
            self.assertEqual(2, len(out.results[0].sourceAnchors))
            self.assertEqual(2, out.results[2].sourceAnchors[0]["pageNumber"])

    def test_exact_decimal_comparators_and_qualitative(self):
        values = [("0", "0", "equal"), ("-2,50", "-2.50", "equal"), ("1.234e-15", "1.234e-15", "equal"),
                  ("<0,10", "0.10", "less_than"), ("≤2,5", "2.5", "less_than_or_equal"),
                  (">-1", "-1", "greater_than"), (">=0", "0", "greater_than_or_equal"),
                  ("0.123456789012345678901234567890123456789", "0.123456789012345678901234567890123456789", "equal"),
                  ("Negatif", None, None), ("1.234", None, None), (None, None, None)]
        out = self.parse({"size": (1200, 720), "widths": {"rawValue": 260},
                          "rows": [record(f"T{i}", value=v) for i, (v, _, _) in enumerate(values)]})
        self.assertEqual(len(values), len(out.results))
        for row, (raw, value, comparator) in zip(out.results, values):
            self.assertEqual(raw, row.rawValue)
            self.assertEqual(Decimal(value) if value is not None else None, row.value)
            self.assertEqual(comparator, row.comparator)
            self.assertEqual("unknown", row.flag)
        self.assertIn("ambiguous_separator", out.results[-2].warnings)
        self.assertIn("missing_value", out.results[-1].warnings)

    def test_comma_needs_explicit_context_and_unknown_fields_stay_raw(self):
        row, = self.parse({"comma": False, "rows": [record(value="<0,10", reference="< 4", flag="H", unit=None)]}).results
        self.assertEqual((None, "less_than", "<0,10", "< 4", "H", None),
                         (row.value, row.comparator, row.rawValue, row.rawReference, row.sourceFlag, row.rawUnit))
        self.assertIn("decimal_context_missing", row.warnings)
        self.assertIsNone(row.referenceHigh)

    def test_no_reference_evaluation_or_unit_conversion(self):
        row, = self.parse({"rows": [record(value="999", reference="1 - 2", flag="L", unit="sentetik/birim")]}).results
        self.assertEqual("unknown", row.flag)
        self.assertEqual("L", row.sourceFlag)
        self.assertIsNone(row.unit)

    def test_optional_code_column_and_missing_name(self):
        row, = self.parse({"order": [key for key in STANDARD if key != "testCode"]}).results
        self.assertIsNone(row.testCode)
        self.assertEqual("Şeker ölçümü", row.testName)
        missing, = self.parse({"rows": [record(name=None)]}).results
        self.assertIsNone(missing.testName)
        self.assertEqual(Decimal(0), missing.value)
        self.assertIn("missing_test_name", missing.warnings)

    def test_ambiguous_and_reversed_reference_ranges(self):
        for reference in ("1.234 - 2.345", "5 - 2", "Kadın 1 - 2", "< 3"):
            row, = self.parse({"rows": [record(reference=reference)]}).results
            self.assertEqual(reference, row.rawReference)
            self.assertIsNone(row.referenceLow)
            self.assertIsNone(row.referenceHigh)

    def test_row_date_precision_meaning_and_missing_dates(self):
        dates = ["2026-11-29", "28.11.2026", "2026-11-29T11:22:33+03:00", "2026-11-29T11:22:33", "2026-02-30", None, "2026-11"]
        out = self.parse({"rows": [record(f"T{i}", date=d) for i, d in enumerate(dates)]})
        self.assertEqual("2026-11-29", out.results[0].sourceDate)
        self.assertEqual("2026-11-28", out.results[1].sourceDate)
        self.assertEqual("2026-11-29T11:22:33+03:00", out.results[2].sourceAt)
        self.assertIsNone(out.results[2].sourceDate)
        for row in out.results[3:]:
            self.assertIsNone(row.sourceDate)
            self.assertIsNone(row.sourceAt)
        self.assertEqual("result", out.results[0].dateKind)
        self.assertEqual("unknown", out.results[5].dateKind)
        for label, kind in (("Örnek tarihi", "collection"), ("Tarih", "unknown")):
            self.assertEqual(kind, self.parse({"date_header": label}).results[0].dateKind)

    def test_shifted_value_is_not_attached_to_neighbor(self):
        for ruled in (False, True):
            out = self.parse({"ruled": ruled, "rows": [record("T1", value="777", shift_y={"rawValue": 13}), record("T2", value="8")]})
            self.assertEqual("partial", out.coverage)
            self.assertIsNone(out.results[0].value)
            self.assertEqual(Decimal(8), out.results[1].value)
            evidence = out.pages[0]["unassociatedEvidence"]
            self.assertTrue(any(e["text"] == "777" for e in evidence))

    def test_cell_crossing_column_is_kept_as_unassociated_evidence(self):
        out = self.parse({"rows": [record(value="123456789012345678901234567890123456789012345678901234567890")]})
        self.assertEqual("none", out.coverage)
        self.assertTrue(out.pages[0]["unassociatedEvidence"])

    def test_overlaid_value_cannot_become_a_neighbor_result(self):
        out = self.parse({"rows": [record("T1", value="777", shift_y={"rawValue": 40}), record("T2", value="8")]})
        self.assertEqual("partial", out.coverage)
        self.assertIsNone(out.results[0].value)
        self.assertEqual(1, len(out.results))
        self.assertTrue(out.pages[0]["unassociatedEvidence"])

    def test_raster_mixed_blank_and_unsupported_routing(self):
        out = self.parse({}, {"kind": "raster"}, {"kind": "mixed"}, {"kind": "unsupported"}, {"kind": "blank"})
        self.assertEqual("partial", out.coverage)
        self.assertEqual(["text", "raster", "mixed", "text", "blank"], [p["kind"] for p in out.pages])
        self.assertEqual(["parsed", "ocr_required", "partial", "unsupported", "unsupported"], [p["route"] for p in out.pages])
        self.assertEqual(2, len(out.results))
        for kind in ("raster", "blank", "unsupported"):
            empty = self.parse({"kind": kind})
            self.assertEqual("none", empty.coverage)
            self.assertEqual([], empty.results)

    def test_fullpage_raster_intersecting_crop_still_requires_ocr(self):
        out = self.parse({"kind": "raster", "image_box": (0, 0, 1000, 720), "crop": (20, 20, 980, 700)})
        self.assertEqual("raster", out.pages[0]["kind"])
        self.assertEqual("ocr_required", out.pages[0]["route"])

    def test_nonzero_media_origin(self):
        # Move the media origin, leaving content at its original PDF coordinates.
        out = self.parse({"media_origin": (10, 20)})
        anchor = out.results[0].sourceAnchors[0]["bbox"]
        for actual, expected in zip(anchor, [30 / 1000, 143 / 720, 744 / 1000, 153 / 720]):
            self.assertAlmostEqual(actual, expected, delta=.004)

    def test_same_bytes_same_evidence(self):
        data = build({"ruled": True}, {"order": PERMUTED})
        self.assertEqual(data, build({"ruled": True}, {"order": PERMUTED}))
        self.assertEqual(asdict(parse_pdf(data).extraction), asdict(parse_pdf(data).extraction))

    def test_display_anchors_and_crop_rotation_geometry(self):
        # Independent drawing bounds, in original top-origin points. The Vera 9pt
        # glyph band at baseline 130 is approximately [123,133]. Date ends at 754.
        for width, height in ((1000, 720), (1100, 800)):
            for rotation in (0, 90, 180, 270):
                for crop in (None, (20, 20, width - 20, height - 20)):
                    out = self.parse({"size": (width, height), "rotation": rotation, "crop": crop})
                    anchor = out.results[0].sourceAnchors[0]
                    self.assertEqual(1, anchor["pageNumber"])
                    bounds = [v for v in anchor["bbox"]]
                    x0, y0, x1, y1 = 40, 123, 754, 133
                    if crop:
                        x0, y0, x1, y1 = x0 - 20, y0 - 20, x1 - 20, y1 - 20
                    cw, ch = (width - 40, height - 40) if crop else (width, height)
                    if rotation == 90:
                        expected = [(ch - y1) / ch, x0 / cw, (ch - y0) / ch, x1 / cw]
                    elif rotation == 180:
                        expected = [(cw - x1) / cw, (ch - y1) / ch, (cw - x0) / cw, (ch - y0) / ch]
                    elif rotation == 270:
                        expected = [y0 / ch, (cw - x1) / cw, y1 / ch, (cw - x0) / cw]
                    else:
                        expected = [x0 / cw, y0 / ch, x1 / cw, y1 / ch]
                    for actual, target in zip(bounds, expected):
                        self.assertAlmostEqual(actual, target, delta=.004, msg=str((width, rotation, crop, bounds, expected)))


if __name__ == "__main__":
    unittest.main()
