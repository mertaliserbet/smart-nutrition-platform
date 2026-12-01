from decimal import Decimal
import unittest

from lab_pdf_parser import parse_pdf
from .clinical_fixtures import clinical_pdf, ROWS


class ClinicalLayoutTests(unittest.TestCase):
    def test_independent_layouts_and_holdouts(self):
        for style in ("enabiz", "plain", "grouped"):
            for holdout in (False, True):
                with self.subTest(style=style, holdout=holdout):
                    result = parse_pdf(clinical_pdf(style, holdout=holdout))
                    self.assertIsNone(result.error_code)
                    rows = result.extraction.results
                    self.assertEqual(len(ROWS), len(rows))
                    by_name = {r.testName: r for r in rows}
                    self.assertEqual({r[0] for r in ROWS}, set(by_name))
                    ferritin = by_name["Ferritin Serum"]
                    self.assertEqual(("21,75", Decimal("21.75"), "ng/mL", Decimal(10), Decimal(80)),
                                     (ferritin.rawValue, ferritin.value, ferritin.rawUnit, ferritin.referenceLow, ferritin.referenceHigh))
                    self.assertEqual(Decimal("0.05"), by_name["Sentetik çok satırlı\nölçüm"].value)
                    self.assertEqual("less_than", by_name["Sentetik çok satırlı\nölçüm"].comparator)
                    self.assertIsNone(by_name["Belirsiz ayraç"].value)
                    self.assertIn("ambiguous_separator", by_name["Belirsiz ayraç"].warnings)
                    self.assertIsNone(by_name["Tek taraflı aralık"].referenceLow)
                    self.assertIsNone(by_name["Eksik sonuç"].value)
                    self.assertEqual("Negatif", by_name["Nitel test"].rawValue)
                    for row in rows:
                        self.assertEqual(("pending_review", "unknown", None), (row.reviewStatus, row.flag, row.unit))
                        self.assertTrue(row.sourceAnchors)
                        self.assertTrue(all(0 <= n <= 1 for a in row.sourceAnchors for n in a["bbox"]))

    def test_raw_inline_and_separate_flags_are_not_interpreted(self):
        for style, expected in (("plain", "H"), ("grouped", "*")):
            result = parse_pdf(clinical_pdf(style))
            row = next(r for r in result.extraction.results if r.testName == "HGB Tam Kan")
            self.assertEqual(expected, row.sourceFlag)
            self.assertEqual(Decimal("10.9"), row.value)
            self.assertEqual("unknown", row.flag)

    def test_compact_ranges_stay_lexical_and_conditional_ranges_stay_raw(self):
        from lab_pdf_parser.fields import parse_fields
        from lab_pdf_parser.models import LabResultDraft
        for raw, expected in (("10-80", (10, 80)), ("-2--1", (-2, -1)), ("0,4–1,2", (Decimal(".4"), Decimal("1.2"))),
                              ("Kadın: 1-2", (None, None)), ("> 60", (None, None)), ("80-10", (None, None))):
            with self.subTest(raw=raw):
                row = LabResultDraft(position=0, source="pdf_text", rawReference=raw)
                parse_fields(row, True, "unknown", ambiguous_grouping=True)
                self.assertEqual(expected, (row.referenceLow, row.referenceHigh))
                self.assertEqual(raw, row.rawReference)


if __name__ == "__main__":
    unittest.main()
