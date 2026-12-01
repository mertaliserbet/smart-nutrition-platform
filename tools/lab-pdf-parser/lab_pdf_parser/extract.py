"""Supported synthetic layouts: left-aligned header columns, optional cell grid.

Required headers: Test adı, Sonuç (permutations allowed). Optional columns: Kod,
Birim, Referans, Bayrak, Tarih / Örnek tarihi / Sonuç tarihi. A name/code starts a
record; name-only continuation lines are allowed within the same ruled cell or
within 12 points for an unruled row. Everything else remains unassociated evidence.
Comma decimals require the explicit page marker 'Sayı biçimi: virgül'.
"""

from copy import copy
from io import BytesIO
import unicodedata
import pdfplumber
from pdfplumber.page import Page

from .fields import parse_fields
from .models import Extraction, LabResultDraft


class ParseFailure(Exception):
    pass


HEADERS = {"kod": "testCode", "test kodu": "testCode", "loinc": "testCode",
           "test adi": "testName", "test": "testName", "tahlil": "testName", "tetkik adi": "testName",
           "sonuc": "rawValue", "birim": "rawUnit", "birimi": "rawUnit", "sonuc birimi": "rawUnit",
           "referans": "rawReference", "referans degeri": "rawReference", "referans degerleri": "rawReference",
           "referans araligi": "rawReference", "bayrak": "sourceFlag", "isaret": "sourceFlag",
           "tarih": "dateRaw", "ornek tarihi": "dateRaw", "sonuc tarihi": "dateRaw"}


def lower(text):
    return text.replace("İ", "i").replace("I", "ı").lower()


def header_key(text):
    # Only fixed column labels are normalized. Analyte names/units are never
    # guessed, corrected or mapped by this function.
    text = lower(text).replace("ı", "i")
    return " ".join("".join(c for c in unicodedata.normalize("NFKD", text)
                             if not unicodedata.combining(c)).strip(" :").split())


def header_field(text):
    key = header_key(text)
    return HEADERS.get(key) or next((field for label, field in HEADERS.items() if label.replace(" ", "") == key.replace(" ", "")), None)


def box(items):
    return [min(x["x0"] for x in items), min(x["top"] for x in items),
            max(x["x1"] for x in items), max(x["bottom"] for x in items)]


class Geometry:
    def __init__(self, page):
        # Parse unrotated content once; /Rotate is applied only to evidence.
        obj = copy(page.page_obj)
        obj.attrs = {**obj.attrs, "Rotate": 0}
        obj.rotate = 0
        self.page = Page(page.pdf, obj, page.page_number)
        self.media = self.page.mediabox
        self.width, self.height = self.page.width, self.page.height
        self.rotation = page.rotation
        if self.rotation not in (0, 90, 180, 270):
            raise ParseFailure("unsupported_page_geometry")
        raw_crop = list(map(float, obj.cropbox))
        mx, my = map(float, obj.mediabox[:2])
        # pdfplumber adds MediaBox origin to object coordinates; remove it below.
        self.crop = [raw_crop[0] - mx, self.height - (raw_crop[3] - my),
                     raw_crop[2] - mx, self.height - (raw_crop[1] - my)]
        if not (0 <= self.crop[0] < self.crop[2] <= self.width and
                0 <= self.crop[1] < self.crop[3] <= self.height):
            raise ParseFailure("unsupported_page_geometry")
        self.display_crop = self.rotate_box(self.crop)

    def local_box(self, item):
        x0, top, x1, bottom = box([item])
        return [x0 - self.media[0], top - self.media[1],
                x1 - self.media[0], bottom - self.media[1]]

    def rotate_box(self, bounds):
        def point(x, y):
            if self.rotation == 90:
                return self.height - y, x
            if self.rotation == 180:
                return self.width - x, self.height - y
            if self.rotation == 270:
                return y, self.width - x
            return x, y
        x0, y0, x1, y1 = bounds
        points = [point(x, y) for x in (x0, x1) for y in (y0, y1)]
        return [min(x for x, y in points), min(y for x, y in points),
                max(x for x, y in points), max(y for x, y in points)]

    def anchor(self, items):
        bounds = self.local_box(dict(zip(("x0", "top", "x1", "bottom"), box(items))))
        bounds = self.rotate_box(bounds)
        cx, cy, cr, cb = self.display_crop
        result = [(bounds[0] - cx) / (cr - cx), (bounds[1] - cy) / (cb - cy),
                  (bounds[2] - cx) / (cr - cx), (bounds[3] - cy) / (cb - cy)]
        return {"pageNumber": self.page.page_number,
                "bbox": [round(min(1, max(0, x)), 8) for x in result]}

    def visible(self, item):
        x0, y0, x1, y1 = self.local_box(item)
        a, b, c, d = self.crop
        return x0 >= a and y0 >= b and x1 <= c and y1 <= d

    def intersects(self, item):
        x0, y0, x1, y1 = self.local_box(item)
        a, b, c, d = self.crop
        return x1 > a and y1 > b and x0 < c and y0 < d


def lines(words):
    groups = []
    for word in sorted(words, key=lambda w: (w["top"], w["x0"], w["text"])):
        if groups and abs(word["top"] - groups[-1][0]["top"]) <= 2:
            groups[-1].append(word)
        else:
            groups.append([word])
    return [sorted(group, key=lambda w: w["x0"]) for group in groups]


def header(line, following=None):
    found = []
    index = 0
    kind = "unknown"
    while index < len(line):
        hit = False
        for count in (3, 2, 1):
            part = line[index:index + count]
            text = header_key(" ".join(w["text"] for w in part))
            field = header_field(text)
            if len(part) == count and field:
                found.append((part[0]["x0"], field, part))
                if text == "ornek tarihi":
                    kind = "collection"
                elif text == "sonuc tarihi":
                    kind = "result"
                index += count
                hit = True
                break
        if not hit:
            return None
    used_following = False
    if following and following[0]["top"] - line[0]["top"] <= 22:
        tails = {"birimi": "rawUnit", "degeri": "rawReference", "degerleri": "rawReference", "araligi": "rawReference", "adi": "testName"}
        if all(header_key(w["text"]) in tails for w in following):
            for word in following:
                center = (word["x0"] + word["x1"]) / 2
                nearest = min(range(len(found)), key=lambda n: abs(center - (found[n][2][0]["x0"] + found[n][2][-1]["x1"]) / 2))
                left, field, parts = found[nearest]
                if abs(center - (parts[0]["x0"] + parts[-1]["x1"]) / 2) > 30:
                    return None
                found[nearest] = (min(left, word["x0"]), tails[header_key(word["text"])], parts + [word])
            used_following = True
    names = [x[1] for x in found]
    if not {"testName", "rawValue"}.issubset(names) or len(set(names)) != len(names):
        return None
    return found, kind, used_following


def extract_page(page, start):
    geometry = Geometry(page)
    base = geometry.page
    chars = [c for c in base.chars if geometry.visible(c) and c["text"].strip()]
    images = [i for i in base.images if geometry.intersects(i)]
    decision = {"pageNumber": page.page_number, "kind": "blank", "route": "unsupported",
                "rotation": geometry.rotation,
                "displaySize": [geometry.display_crop[2] - geometry.display_crop[0],
                                geometry.display_crop[3] - geometry.display_crop[1]],
                "warnings": [], "unassociatedEvidence": []}
    if not chars:
        decision.update(kind="raster" if images else "blank", route="ocr_required" if images else "unsupported")
        decision["warnings"].append("ocr_required" if images else "empty_page")
        return [], decision
    decision["kind"] = "mixed" if images else "text"
    if images:
        decision["warnings"].append("ocr_required")
    if any(not c.get("upright", True) or "(cid:" in c["text"] for c in chars):
        decision["warnings"].append("unsupported_text_orientation_or_encoding")
        return [], decision
    words = [w for w in base.extract_words(x_tolerance=1.5, y_tolerance=2, keep_blank_chars=False, return_chars=True)
             if geometry.visible(w)]
    if len(words) > 40000:
        raise ParseFailure("content_limit_exceeded")
    grouped = lines(words)
    comma = any(lower(" ".join(w["text"] for w in line)) == "sayı biçimi: virgül" for line in grouped)
    columns = None
    rows = []
    current = None
    last_top = None
    date_kind = "unknown"
    row_date_kinds = {}
    horizontal = sorted({round(e["top"], 2) for e in base.edges if abs(e["top"] - e["bottom"]) < .5 and e["width"] > 100})
    row_band = None
    clinical = False
    skip = False
    for index, line in enumerate(grouped):
        if skip:
            skip = False
            continue
        parsed_header = header(line, grouped[index + 1] if index + 1 < len(grouped) else None)
        if parsed_header:
            columns, date_kind, skip = parsed_header
            clinical = {key for _, key, _ in columns}.issuperset({"testName", "rawValue", "rawUnit", "rawReference"}) and not any(key == "testCode" for _, key, _ in columns)
            current = None
            continue
        if columns is None:
            continue
        raw = " ".join(w["text"] for w in line)
        if lower(raw) == "sayı biçimi: virgül":
            continue
        if clinical and ("laboratuvar" in header_key(raw) or header_key(raw) in {"hemogram", "tam kan sayimi (hemogram) tam kan"}):
            current = None
            continue
        cells = {key: [] for _, key, _ in columns}
        if clinical and "sourceFlag" not in cells:
            cells["sourceFlag"] = []
        # Clinical headers are often centered; values must stay within one
        # column, while a wrapped analyte label may extend beyond its heading.
        margins = [min(12, max(3, (columns[i + 1][0] - left) * .1)) if i + 1 < len(columns) else 12
                   for i, (left, _, _) in enumerate(columns)] if clinical else [3] * len(columns)
        boundaries = [left - margin for (left, _, _), margin in zip(columns, margins)]
        if clinical:
            boundaries[0] = geometry.crop[0]
            for i, (_, key, parts) in enumerate(columns):
                if key == "testName" and i > 0:
                    previous_right = max(w["x1"] for w in columns[i - 1][2])
                    boundaries[i] = (previous_right + min(w["x0"] for w in parts)) / 2
        unsafe = False
        for word in line:
            glyphs = word["chars"]
            # A displaced value superimposed on a neighbor must not silently
            # become a longer valid number after PDF text tokenization.
            for previous, following in zip(glyphs, glyphs[1:]):
                overlap = min(previous["x1"], following["x1"]) - max(previous["x0"], following["x0"])
                narrow = min(previous["x1"] - previous["x0"], following["x1"] - following["x0"])
                if narrow > 0 and overlap > .6 * narrow:
                    unsafe = True
            if clinical and word["text"] in {"*", "H", "L", "N", "H+", "L+"}:
                cells["sourceFlag"].append(word)
                continue
            candidates = [key for i, (_, key, _) in enumerate(columns)
                          if ((word["x0"] + word["x1"]) / 2 if clinical and key == "testName" else word["x0"]) >= boundaries[i] and
                          (i == len(columns) - 1 or
                           ((word["x0"] + word["x1"]) / 2 if clinical and key == "testName" else word["x1"]) < boundaries[i + 1])]
            if len(candidates) != 1:
                unsafe = True
            else:
                cells[candidates[0]].append(word)
        texts = {key: " ".join(w["text"] for w in items) or None for key, items in cells.items()}
        anchor = geometry.anchor(line)
        physical = {"text": raw, "cells": texts, "sourceAnchor": anchor,
                    "fieldAnchors": {key: geometry.anchor(items) for key, items in cells.items() if items}}
        top = line[0]["top"]
        band = sum(y < top for y in horizontal) if horizontal else None
        starts_row = bool(texts.get("testCode") or texts.get("testName"))
        continuation = (not unsafe and current is not None and texts.get("testName") and
                        all(not value for key, value in texts.items() if key != "testName") and
                        (band == row_band if horizontal else top - last_top <= 12))
        if continuation:
            current.testName += "\n" + texts["testName"]
            current.sourceAnchors.append(anchor)
            current.rawCells.append(physical)
            last_top = top
        elif starts_row and not unsafe and (band != row_band or not horizontal):
            current = LabResultDraft(position=start + len(rows), **texts,
                                     sourceAnchors=[anchor], rawCells=[physical])
            rows.append(current)
            row_date_kinds[current.position] = date_kind
            current._clinical_locale = clinical
            row_band, last_top = band, top
        else:
            decision["unassociatedEvidence"].append(physical)
            decision["warnings"].append("unreliable_row_alignment")
            if current is not None:
                current.warnings.append("nearby_unassociated_evidence")
            current = None
    for row in rows:
        clinical_locale = vars(row).pop("_clinical_locale", False)
        parse_fields(row, comma or clinical_locale, row_date_kinds[row.position], ambiguous_grouping=clinical_locale and not comma)
        if not row.testName:
            row.warnings.append("missing_test_name")
        if not row.rawUnit:
            row.warnings.append("missing_unit")
        for key, value in vars(row).items():
            if isinstance(value, str) and ("\0" in value or len(value) > (200 if key in ("testName", "testCode", "rawUnit") else 2000)):
                raise ParseFailure("field_limit_exceeded")
        row.warnings = sorted(set(row.warnings))
    if not rows:
        decision["warnings"].append("unsupported_document_layout")
        # Preserve visible text/coordinates even when no headers are recognized.
        if not decision["unassociatedEvidence"]:
            decision["unassociatedEvidence"] = [{"text": " ".join(w["text"] for w in line),
                                                  "sourceAnchor": geometry.anchor(line)} for line in grouped]
    decision["warnings"] = sorted(set(decision["warnings"]))
    decision["route"] = ("partial" if decision["warnings"] else "parsed") if rows else ("ocr_required" if images else "unsupported")
    return rows, decision


def extract(data: bytes, max_pages=20):
    if not data.startswith(b"%PDF-") or not data.rstrip().endswith(b"%%EOF"):
        raise ParseFailure("invalid_document")
    # pdfminer normally tries its default empty password during construction.
    # Replace only that hook in this private worker: reject before any handler,
    # password authentication or decryption can run.
    from pdfminer.pdfdocument import PDFDocument

    encryption_detected = False

    class NoPasswordDocument(PDFDocument):
        def _initialize_password(self, password=""):
            nonlocal encryption_detected
            encryption_detected = True
            raise ParseFailure("encrypted_document")

    original_document = pdfplumber.pdf.PDFDocument
    pdfplumber.pdf.PDFDocument = NoPasswordDocument
    try:
        pdf = pdfplumber.open(BytesIO(data), strict_metadata=True)
    except Exception:
        if encryption_detected:
            raise ParseFailure("encrypted_document") from None
        raise
    finally:
        pdfplumber.pdf.PDFDocument = original_document
    result = Extraction()
    with pdf:
        if pdf.doc.encryption is not None:
            raise ParseFailure("encrypted_document")
        for page in pdf.pages:
            if page.page_number > max_pages:
                raise ParseFailure("page_limit_exceeded")
            rows, decision = extract_page(page, len(result.results))
            result.results.extend(rows)
            result.pages.append(decision)
            page.close()
            if len(result.results) > 1000:
                raise ParseFailure("result_limit_exceeded")
    if not result.pages:
        raise ParseFailure("invalid_document")
    result.coverage = ("complete" if all(p["route"] == "parsed" for p in result.pages) else "partial") if result.results else "none"
    result.warnings = sorted({w for p in result.pages for w in p["warnings"]})
    return result
