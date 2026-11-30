"""Use U9's real parser/field rules, without copying or modifying its source.

OCR tokens are projected to a byte-only text PDF solely for U9 layout parsing.
Every emitted sourceAnchor is replaced with the contributing ORIGINAL OCR boxes;
projection geometry is never represented as source evidence. Unknown alignment
stays in raw OCR/page evidence. No fuzzy header correction or analyte mapping.
"""

from io import BytesIO
from pathlib import Path

from .geometry import union
from .policy import ExtractionError


def text_pdf(data):
    from lab_pdf_parser.extract import ParseFailure, extract
    try:
        return extract(data)
    except ParseFailure as exc:
        code = str(exc)
        if code not in ("encrypted_document", "page_limit_exceeded", "unsupported_page_geometry"):
            code = "invalid_document"
        raise ExtractionError("unsupported_transform" if code == "unsupported_page_geometry" else code) from None
    except Exception:
        raise ExtractionError("invalid_document") from None


def _project(tokens, width, height):
    import reportlab
    from reportlab.pdfbase import pdfmetrics
    from reportlab.pdfbase.ttfonts import TTFont
    from reportlab.pdfgen import canvas
    font = Path(reportlab.__file__).parent / "fonts" / "Vera.ttf"
    if "OcrEvidenceVera" not in pdfmetrics.getRegisteredFontNames():
        pdfmetrics.registerFont(TTFont("OcrEvidenceVera", str(font)))
    projection_width = 600
    scale = projection_width / width
    page_height = height * scale
    buffer = BytesIO()
    pdf = canvas.Canvas(buffer, pagesize=(projection_width, page_height), invariant=1)
    groups = []
    for token in sorted(tokens, key=lambda t: (t["workingBox"][1], t["workingBox"][0], t["index"])):
        x0, y0, x1, y1 = token["workingBox"]
        center = (y0 + y1) / 2
        if groups and abs(center - groups[-1][0]) <= min(y1 - y0, groups[-1][1]) * .3:
            groups[-1][2].append(token)
        else:
            groups.append([center, y1 - y0, [token]])
    for center, height_in_pixels, group in groups:
        size = min(12, max(3, height_in_pixels * scale * .7))
        baseline = center * scale + size * .3
        for token in group:
            x0, y0, x1, y1 = token["workingBox"]
            text = token["text"]
            text_width = pdfmetrics.stringWidth(text, "OcrEvidenceVera", size)
            if text_width <= 0:
                continue
            available = max(.5, (x1 - x0) * scale)
            item = pdf.beginText(x0 * scale, page_height - baseline)
            item.setFont("OcrEvidenceVera", size)
            item.setHorizScale(available / text_width * 100)
            item.textOut(text)
            pdf.drawText(item)
            token["projectionCenter"] = [(x0 + x1) / 2 / width, (baseline - size * .3) / page_height]
    pdf.showPage()
    pdf.save()
    return buffer.getvalue()


def _matches(bounds, tokens):
    left, top, right, bottom = bounds
    return [t for t in tokens if "projectionCenter" in t and
            left - .002 <= t["projectionCenter"][0] <= right + .002 and
            top - .004 <= t["projectionCenter"][1] <= bottom + .004]


def rows_from_ocr(tokens, working_size, page_number):
    if not tokens:
        return [], ["empty_ocr_output"]
    from lab_pdf_parser.extract import HEADERS, lower
    if any(t["score"] < .85 and lower(t["text"]) in HEADERS for t in tokens):
        return [], ["low_ocr_confidence", "unsupported_document_layout"]
    # An uncertain locale marker cannot authorize comma interpretation. Keep it
    # in raw OCR evidence, but do not provide it as U9 parsing context.
    layout_tokens = [dict(t) for t in tokens if not (t["score"] < .85 and lower(t["text"]) == "sayı biçimi: virgül")]
    projected = text_pdf(_project(layout_tokens, *working_size))
    rows = []
    claimed = set()
    warnings = list(projected.warnings)
    for row in projected.results:
        contributors = []
        for item in row.sourceAnchors:
            contributors.extend(_matches(item["bbox"], layout_tokens))
        by_index = {t["index"]: t for t in contributors}
        if not by_index or claimed.intersection(by_index):
            warnings.append("unreliable_ocr_row_alignment")
            continue
        claimed.update(by_index)
        selected = sorted(by_index.values(), key=lambda t: t["index"])
        row.source = "ocr"
        row.sourceAnchors = [t["sourceAnchor"] for t in selected]
        for cell in row.rawCells:
            matches = _matches(cell["sourceAnchor"]["bbox"], layout_tokens)
            cell["sourceAnchor"] = union([t["sourceAnchor"] for t in matches]) if matches else union(row.sourceAnchors)
            cell["ocrSpanIndices"] = [t["index"] for t in matches]
        row.warnings.append("ocr_requires_expert_review")
        if any(t["score"] < .85 for t in selected):
            row.warnings.append("low_ocr_confidence")
            # Keep raw evidence; never fill a semantic number/date from uncertain OCR.
            row.value = row.referenceLow = row.referenceHigh = None
            row.comparator = None
            row.sourceAt = row.sourceDate = None
            warnings.append("low_ocr_confidence")
        row.warnings = sorted(set(row.warnings))
        rows.append(row)
    if any(t["index"] not in claimed and t["score"] < .85 for t in tokens):
        warnings.append("low_ocr_confidence")
    return rows, sorted(set(warnings))
