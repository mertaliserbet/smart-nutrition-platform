"""Geometric OCR table association; raw boxes stay the only source evidence.

No clinical names, LOINC identities, units or reference flags are inferred here.
Column labels use the PDF parser's explicit aliases and fields use its lexical
rules. Body boxes are never flattened to a synthetic PDF baseline.
"""
from bisect import bisect_left
from statistics import median
import re

from lab_pdf_parser.extract import header, header_field, header_key
from lab_pdf_parser.fields import parse_fields
from lab_pdf_parser.models import LabResultDraft
from .geometry import union

NUM = r"[+-]?(?:\d+(?:[.,]\d+)?|[.,]\d+)(?:[eE][+-]?\d+)?"
VALUE = re.compile(rf"^(?:(?:H\+?|L\+?|N|\*)\s*)?(?:<=|>=|[<>≤≥=])?\s*{NUM}$")
RANGE = re.compile(rf"^\s*{NUM}\s*[-–]\s*{NUM}\s*$")
QUALITATIVE = {"negatif", "pozitif", "neg", "pos", "negative", "positive", "hesaplanamadi", "hesaplanamadi!"}


def center(word):
    return (word["top"] + word["bottom"]) / 2


def overlap(first, second):
    height = min(first["bottom"] - first["top"], second["bottom"] - second["top"])
    return max(0, min(first["bottom"], second["bottom"]) - max(first["top"], second["top"])) / max(.01, height)


def lines(words, overrides=None):
    groups = []
    for word in sorted(words, key=lambda w: (w["top"], w["x0"])):
        y = (overrides or {}).get(word["index"], center(word))
        group = next((g for g in reversed(groups[-3:]) if abs(y - g[0]) <= max(1, min(word["bottom"] - word["top"], g[1]) * .45)), None)
        if group is None:
            groups.append([y, word["bottom"] - word["top"], [word]])
        else:
            group[2].append(word)
    return [sorted(group[2], key=lambda w: w["x0"]) for group in sorted(groups, key=lambda g: g[0])]


def header_overrides(words):
    bands = []
    for word in words:
        field = header_field(word["text"])
        if not field:
            continue
        band = next((b for b in bands if abs(center(word) - b[0]) <= max(5, (word["bottom"] - word["top"]) * .85)), None)
        if band is None:
            band = [center(word), []]
            bands.append(band)
        band[1].append((field, word))
    return {w["index"]: b[0] for b in bands if {f for f, _ in b[1]}.issuperset({"testName", "rawValue"})
            for _, w in b[1] if header_key(w["text"]) not in {"birimi", "degeri", "degerleri", "araligi", "adi"}}


def multiline_header(line, following):
    """Recover an explicit unit suffix without guessing duplicate 'Sonuç' labels.

    OCR sometimes adds a separate glyph before 'Birimi' and damages 'Değeri'.
    The exact word Birimi is required to disambiguate the second result label;
    an exact Referans prefix already names its column. Other unknown labels fail.
    Original tokens and confidence remain attached to the column that needs them.
    """
    if not following or min(w["top"] for w in following) - min(w["top"] for w in line) > 22:
        return None
    columns = [(w["x0"], header_field(w["text"]), [w]) for w in line]
    if any(field is None for _, field, _ in columns):
        return None
    tails = {"birimi": "rawUnit", "degeri": "rawReference", "degerleri": "rawReference", "araligi": "rawReference", "adi": "testName"}
    decoration, unit_suffix = [], False
    for word in following:
        x = (word["x0"] + word["x1"]) / 2
        at = min(range(len(columns)), key=lambda n: abs(x - (columns[n][2][0]["x0"] + columns[n][2][-1]["x1"]) / 2))
        left, field, parts = columns[at]
        if abs(x - (parts[0]["x0"] + parts[-1]["x1"]) / 2) > 30:
            return None
        known = {tails[token] for token in header_key(word["text"]).split() if token in tails}
        if len(known) == 1:
            target = known.pop()
            if target == "rawUnit" and field == "rawValue":
                columns[at] = (min(left, word["x0"]), target, parts + [word])
                unit_suffix = True
            elif target == field:
                decoration.append(word)  # Explicit prefix already identifies it.
            else:
                return None
        elif field == "rawReference":
            decoration.append(word)  # No damaged text is turned into a label.
        else:
            return None
    names = [field for _, field, _ in columns]
    if not unit_suffix or not {"testName", "rawValue", "rawUnit", "rawReference"}.issubset(names) or len(set(names)) != len(names):
        return None
    return columns, "unknown", True, decoration


def boundaries(columns, body, width):
    centers = [(min(w["x0"] for w in parts) + max(w["x1"] for w in parts)) / 2 for _, _, parts in columns]
    result = [0] + [(left - min(12, max(3, (left - columns[i - 1][0]) * .1))) for i, (left, _, _) in enumerate(columns) if i] + [width]
    grouped = lines(body)
    for i, (_, field, parts) in enumerate(columns):
        if i == 0:
            continue
        if field == "testName":
            result[i] = (max(w["x1"] for w in columns[i - 1][2]) + min(w["x0"] for w in parts)) / 2
            continue
        low = (centers[i - 1] + centers[i]) / 2
        high = (centers[i] + centers[i + 1]) / 2 if i + 1 < len(columns) else width
        candidates = []
        for line in grouped:
            for n, word in enumerate(line):
                choices = [line[n:n + k] for k in range(1, min(5, len(line) - n) + 1)] if field == "rawReference" else [[word]]
                for choice in choices:
                    text = " ".join(w["text"] for w in choice)
                    middle = (choice[0]["x0"] + choice[-1]["x1"]) / 2
                    if not low < middle < high:
                        continue
                    valid = (field == "rawValue" and (VALUE.fullmatch(text) or header_key(text) in QUALITATIVE or "hesaplanamad" in header_key(text)) or
                             field == "rawReference" and RANGE.fullmatch(text) or
                             field == "rawUnit" and ("/" in text or text in {"%", "fL", "pL", "pg", "ng", "mg", "g", "BIRIM"}))
                    if valid:
                        candidates.append((choice[0]["x0"], min(w["bottom"] - w["top"] for w in choice)))
        if len(candidates) >= 2:
            # A lower boundary is learned from the whole column, never from a
            # neighboring row's value. Reject outliers before choosing its edge.
            typical = median(x for x, _ in candidates)
            close = [(x, h) for x, h in candidates if abs(x - typical) < (high - low) * .35]
            edge = min(x - max(1, h * .2) for x, h in close)
            if result[i - 1] + 4 < edge < result[i + 1] - 4:
                result[i] = edge
    return result


def extract_rows(tokens, working_size, page_number):
    if not tokens:
        return [], ["empty_ocr_output"]
    scale = 600 / working_size[0]
    words = [dict(text=t["text"], index=t["index"], score=t["score"], sourceAnchor=t["sourceAnchor"],
                  x0=t["workingBox"][0] * scale, top=t["workingBox"][1] * scale,
                  x1=t["workingBox"][2] * scale, bottom=t["workingBox"][3] * scale) for t in tokens]
    grouped = lines(words, header_overrides(words))
    tables = []
    skip = False
    for index, line in enumerate(grouped):
        if skip:
            skip = False
            continue
        following = grouped[index + 1] if index + 1 < len(grouped) else None
        found = header(line, following)
        extra = []
        if not found:
            recovered = multiline_header(line, following)
            if recovered:
                *found, extra = recovered
        if found:
            columns, date_kind, skip = found
            parts = [w for _, _, cells in columns for w in cells] + extra
            tables.append({"columns": columns, "dateKind": date_kind, "top": min(w["top"] for w in parts),
                           "bottom": max(w["bottom"] for w in parts), "parts": parts})
    rows, warnings = [], []
    explicit_comma = any(header_key(t["text"]) == "sayi bicimi: virgul" and t["score"] >= .85 for t in tokens)
    for index, table in enumerate(tables):
        columns = table["columns"]
        if any(w["score"] < .85 for _, field, parts in columns if field in {"testName", "rawValue"} for w in parts):
            warnings.extend(["low_ocr_confidence", "unsupported_document_layout"])
            continue
        end = tables[index + 1]["top"] if index + 1 < len(tables) else float("inf")
        body = [w for w in words if w["top"] >= table["bottom"] - 1 and w["top"] < end]
        section_words = set()
        for line in lines(body):
            text = header_key(" ".join(w["text"] for w in line))
            if "laboratuvar" in text and not any(VALUE.fullmatch(w["text"]) for w in line):
                section_words.update(w["index"] for w in line)
        body = [w for w in body if w["index"] not in section_words]
        edges = boundaries(columns, body, 600)
        fields = {field: [] for _, field, _ in columns}
        fields.setdefault("sourceFlag", [])
        value_index = next(i for i, (_, field, _) in enumerate(columns) if field == "rawValue")
        name_index = next(i for i, (_, field, _) in enumerate(columns) if field == "testName")
        name_center = sum(w["x0"] + w["x1"] for w in columns[name_index][2]) / (2 * len(columns[name_index][2]))
        value_center = sum(w["x0"] + w["x1"] for w in columns[value_index][2]) / (2 * len(columns[value_index][2]))
        unassociated = []
        for word in body:
            x = (word["x0"] + word["x1"]) / 2
            if word["text"] in {"*", "H", "L", "N", "H+", "L+"} and "sourceFlag" not in {c[1] for c in columns} and (name_center + value_center) / 2 < x < edges[value_index + 1]:
                fields["sourceFlag"].append(word)
                continue
            hits = [field for i, (_, field, _) in enumerate(columns) if edges[i] <= x < edges[i + 1]]
            if len(hits) == 1:
                fields[hits[0]].append(word)
            else:
                unassociated.append(word)
        name_lines = lines(fields.get("testName", []))
        name_baselines = [median(center(w) for w in line) for line in name_lines]
        row_pitch = median(b - a for a, b in zip(name_baselines, name_baselines[1:])) if len(name_baselines) >= 3 else None
        records = []
        for line in name_lines:
            text = " ".join(w["text"] for w in line)
            key = header_key(text)
            if "laboratuvar" in key or key in {"hemogram", "tam kan sayimi (hemogram) tam kan"}:
                continue
            if any(fragment in key for fragment in ("uzmani", "imza", "rapor tarihi", "bu rapor", "tibbi", "sonuc raporu")):
                continue
            top, bottom = min(w["top"] for w in line), max(w["bottom"] for w in line)
            box = {"top": top, "bottom": bottom}
            supporting = any(overlap(box, w) >= .45 and (not records or overlap(records[-1], w) < .45)
                             for field, candidates in fields.items()
                             if field not in {"testName", "dateRaw", "sourceFlag"} for w in candidates)
            if not supporting and (key == "tam kan (hemogram)" or key.startswith("idrar tetkiki")):
                continue  # Panel labels remain page evidence, not missing analytes.
            continuation = (center(box) - center(records[-1]) < row_pitch * .7) if records and row_pitch else True
            gap_limit = max(2, (bottom - top) * (.75 if row_pitch else .35))
            if records and not supporting and continuation and top - records[-1]["bottom"] <= gap_limit:
                records[-1]["name"].extend(line)
                records[-1]["bottom"] = bottom
            else:
                records.append({"name": list(line), "top": top, "bottom": bottom, "fields": {}})
        centers = [center(record) for record in records]
        claimed = set()
        for field, candidates in fields.items():
            if field == "testName":
                continue
            for word in candidates:
                at = bisect_left(centers, center(word))
                nearby = [n for n in (at - 1, at, at + 1) if 0 <= n < len(records) and overlap(records[n], word) >= .45]
                if len(nearby) == 1:
                    records[nearby[0]]["fields"].setdefault(field, []).append(word)
                    claimed.add(word["index"])
                else:
                    unassociated.append(word)
        clinical = {field for _, field, _ in columns}.issuperset({"testName", "rawValue", "rawReference", "rawUnit"}) and "testCode" not in fields
        for record in records:
            parts = {"testName": record["name"], **record["fields"]}
            texts = {field: " ".join(w["text"] for w in sorted(items, key=lambda x: (x["top"], x["x0"]))) for field, items in parts.items()}
            # Preserve physical name continuation without inventing a new word.
            texts["testName"] = "\n".join(" ".join(w["text"] for w in line) for line in lines(record["name"]))
            if any(len(value) > (200 if field in {"testCode", "testName", "rawUnit"} else 2000) for field, value in texts.items()):
                warnings.append("unreliable_ocr_row_alignment")
                continue
            selected = [w for items in parts.values() for w in items]
            if any(w["index"] in claimed for w in record["name"]):
                warnings.append("unreliable_ocr_row_alignment")
                continue
            claimed.update(w["index"] for w in record["name"])
            row = LabResultDraft(position=len(rows), source="ocr", **texts)
            parse_fields(row, explicit_comma or clinical, table["dateKind"], ambiguous_grouping=clinical and not explicit_comma)
            row.sourceAnchors = [w["sourceAnchor"] for w in selected]
            row.rawCells = [{"text": texts[field], "cells": {field: texts[field]},
                             "sourceAnchor": union([w["sourceAnchor"] for w in items]), "ocrSpanIndices": [w["index"] for w in items]} for field, items in parts.items()]
            row.warnings.append("ocr_requires_expert_review")
            if not row.rawValue:
                row.warnings.append("missing_value")
            if not row.rawUnit:
                row.warnings.append("missing_unit")
            weak = {field for field, items in parts.items() if any(w["score"] < .85 for w in items)}
            weak.update(field for _, field, parts in columns if any(w["score"] < .85 for w in parts))
            if weak:
                row.warnings.append("low_ocr_confidence")
                warnings.append("low_ocr_confidence")
                if "rawValue" in weak:
                    row.value = row.comparator = None
                if "rawReference" in weak:
                    row.referenceLow = row.referenceHigh = None
                if "dateRaw" in weak:
                    row.sourceDate = row.sourceAt = None
            row.warnings = sorted(set(row.warnings))
            rows.append(row)
        if unassociated:
            warnings.append("unreliable_row_alignment")
    if not rows:
        warnings.append("unsupported_document_layout")
    return rows, sorted(set(warnings))
