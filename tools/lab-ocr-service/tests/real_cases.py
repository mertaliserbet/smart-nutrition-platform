"""Actual PaddleOCR corpus; truth is authored before running any model."""

from dataclasses import dataclass
import math
from PIL import Image, ImageDraw, ImageFont

from lab_ocr_service.policy import Options
from .fixtures import FONT, ORDER, ROWS, encoded, image, pdf


@dataclass
class Case:
    name: str
    data: bytes
    options: Options
    expected: list[dict]
    coverage: str | None = "complete"


def cases():
    order = ["dateRaw", "testName", "testCode", "rawReference", "rawValue", "rawUnit", "sourceFlag"]
    shifted = [{**ROWS[0], "rawValue": "777", "shift_y": {"rawValue": 50}}, {**ROWS[0], "testCode": "B02", "rawValue": "8"}]
    shifted_truth = [{k: v for k, v in shifted[0].items() if k != "shift_y"}, shifted[1]]
    shifted_truth[0]["rawValue"] = None
    unknown = Image.new("RGB", (1800, 1000), "white")
    ImageDraw.Draw(unknown).text((70, 200), "Sentetik serbest düzen", font=ImageFont.truetype(str(FONT), 28), fill="black")
    return [Case("png", encoded(image()), Options(), ROWS),
            Case("jpeg_exif_metadata", encoded(image(), "JPEG", exif=True), Options(), ROWS),
            Case("scanned_pdf_two_pages", pdf(pages=2), Options(), ROWS + ROWS),
            Case("scanned_pdf_twenty_pages", pdf(pages=20), Options(), ROWS * 20),
            Case("mixed_pdf", pdf(mixed=True), Options(), [{"testCode": "P01", "testName": "Metin katmanı", "rawValue": "2"}] + ROWS),
            Case("permuted_repeated_header", encoded(image(order=order, repeat=True)), Options(), ROWS),
            Case("pdf_rotated_cropped", pdf(rotation=90, crop=True), Options(rotation=90), ROWS),
            Case("png_rotated", encoded(image(rotation=90)), Options(rotation=90), ROWS),
            Case("png_deskew", encoded(image(skew=3)), Options(deskew=-3), ROWS),
            Case("blank", encoded(image(quality="blank")), Options(), [], "none"),
            Case("low_quality", encoded(image(quality="low")), Options(), [], None),
            Case("unsupported", encoded(unknown), Options(), [], "none"),
            Case("shifted_cell", encoded(image(rows=shifted)), Options(), shifted_truth, "partial"),
            Case("text_only_pdf", pdf(text_only=True), Options(), [{"testCode": "P01", "testName": "Metin katmanı", "rawValue": "2"}])]


def metrics(case, result):
    fields = correct = characters = edits = 0

    def distance(a, b):
        previous = list(range(len(b) + 1))
        for i, ac in enumerate(a, 1):
            current = [i]
            for j, bc in enumerate(b, 1):
                current.append(min(current[-1] + 1, previous[j] + 1, previous[j - 1] + (ac != bc)))
            previous = current
        return previous[-1]

    actual = result["results"]
    for i, expected in enumerate(case.expected):
        row = actual[i] if i < len(actual) else {}
        for key, value in expected.items():
            fields += 1
            correct += row.get(key) == value
            if value is not None:
                reference = str(value)
                characters += len(reference)
                edits += distance(reference, str(row.get(key) or ""))
    return {"case": case.name, "coverage": result["coverage"], "expectedRows": len(case.expected), "actualRows": len(actual),
            "exactFields": correct, "expectedFields": fields, "characterEdits": edits,
            "expectedCharacters": characters, "cer": edits / characters if characters else None,
            "warnings": result["warnings"], **result["metrics"]}


def check_code_anchors(case, result):
    """Independent drawing rectangles, including explicit source-frame transforms."""
    if not case.expected:
        return True
    for index, expected in enumerate(case.expected):
        if index >= len(result["results"]):
            return False
        row = result["results"][index]
        if expected["testCode"] == "P01":
            bounds = [.035, .09, .09, .13]
            if not all(bounds[0] <= a["bbox"][0] and bounds[1] <= a["bbox"][1] and
                       a["bbox"][2] <= .37 and a["bbox"][3] <= bounds[3] for a in row["sourceAnchors"]):
                return False
            continue
        raster_index = index - 1 if case.name == "mixed_pdf" else index % 5
        x = 830 if case.name == "permuted_repeated_header" else 50
        y = 275 + raster_index * 110 + (85 if case.name == "permuted_repeated_header" and raster_index >= 2 else 0)
        # Rectangle around the hand-drawn code, padded for detector glyph boxes.
        corners = [(a, b) for a in (x - 15, x + 90) for b in (y - 15, y + 50)]
        width, height = 1800, 1000
        if case.name.startswith("scanned_pdf") or case.name in ("mixed_pdf", "pdf_rotated_cropped"):
            top = 536 if case.name == "mixed_pdf" else 46
            corners = [(20 + a * 960 / 1800, top + b * 534 / 1000) for a, b in corners]
            width, height = 1000, 1100 if case.name == "mixed_pdf" else 600
        if case.name == "pdf_rotated_cropped":
            corners = [(580 - (b - 10), a - 10) for a, b in corners]
            width, height = 580, 980
        elif case.name == "png_rotated":
            corners = [(1000 - b, a) for a, b in corners]
            width, height = 1000, 1800
        elif case.name == "png_deskew":
            width, height = 1850, 1094  # PIL's independently generated 3-degree source canvas.
            c, s = math.cos(math.radians(3)), math.sin(math.radians(3))
            corners = [(width / 2 + c * (a - 900) + s * (b - 500),
                        height / 2 - s * (a - 900) + c * (b - 500)) for a, b in corners]
        bounds = [min(a for a, b in corners) / width, min(b for a, b in corners) / height,
                  max(a for a, b in corners) / width, max(b for a, b in corners) / height]
        page_number = 1 + index // 5 if case.name.startswith("scanned_pdf") else 1
        spans = result["pages"][page_number - 1]["ocrSpans"]
        matches = [t["sourceAnchor"] for t in spans if t["text"] == expected["testCode"]]
        if not any(a in row["sourceAnchors"] and a["pageNumber"] == page_number and
                   bounds[0] <= a["bbox"][0] and bounds[1] <= a["bbox"][1] and
                   a["bbox"][2] <= bounds[2] and a["bbox"][3] <= bounds[3] for a in matches):
            return False
    return True
