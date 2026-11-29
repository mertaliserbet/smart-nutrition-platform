"""Synthetic-only drawings and independent expectations, never OCR-derived."""

from io import BytesIO
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont, ImageFilter
from pypdf import PdfReader, PdfWriter
import reportlab
from reportlab.lib.utils import ImageReader
from reportlab.pdfgen import canvas

FONT = Path(reportlab.__file__).parent / "fonts" / "Vera.ttf"
LABELS = {"testCode": "Kod", "testName": "Test adı", "rawValue": "Sonuç", "rawUnit": "Birim",
          "rawReference": "Referans", "sourceFlag": "Bayrak", "dateRaw": "Tarih"}
ORDER = list(LABELS)
WIDTHS = {"testCode": 110, "testName": 540, "rawValue": 220, "rawUnit": 200,
          "rawReference": 290, "sourceFlag": 150, "dateRaw": 240}
ROWS = [dict(testCode="A01", testName="Şeker ölçümü", rawValue="0", rawUnit="mg/dL", rawReference="-1 - 2", sourceFlag="N", dateRaw="29.11.2026"),
        dict(testCode="A02", testName="Çok satırlı\nölçüm adı", rawValue="<0,10", rawUnit="mg/L", rawReference="0 - 2", sourceFlag="L", dateRaw="28.11.2026"),
        dict(testCode="A03", testName="Örnek değer", rawValue="Negatif", rawUnit=None, rawReference=None, sourceFlag=None, dateRaw=None),
        dict(testCode="A04", testName="Bilimsel sayı", rawValue="1.25e-3", rawUnit="U/L", rawReference="-1 - 2", sourceFlag="H", dateRaw="27.11.2026"),
        dict(testCode="A05", testName="Eksik sonuç", rawValue=None, rawUnit=None, rawReference=None, sourceFlag=None, dateRaw=None)]


def image(*, order=ORDER, rows=None, repeat=False, rotation=0, skew=0, quality="normal"):
    rows = rows if rows is not None else ROWS
    picture = Image.new("RGB", (1800, 1000), "white")
    drawing = ImageDraw.Draw(picture)
    font = ImageFont.truetype(str(FONT), 28)
    positions, x = {}, 50
    for key in order:
        positions[key] = x
        x += WIDTHS[key]
    drawing.text((50, 55), "Sayı biçimi: virgül", font=font, fill="black")

    def header(y):
        for key in order:
            drawing.text((positions[key], y), LABELS[key], font=font, fill="black")

    header(165)
    y = 275
    for index, row in enumerate(rows):
        if repeat and index == 2:
            header(y)
            y += 85
        for key in order:
            text = row.get(key)
            if text:
                for part, line in enumerate(text.split("\n")):
                    drawing.text((positions[key], y + part * 32 + row.get("shift_y", {}).get(key, 0)), line, font=font, fill="black")
        y += 110
    if quality == "blank":
        picture = Image.new("RGB", picture.size, "white")
    elif quality == "low":
        picture = picture.resize((180, 100)).resize((1800, 1000)).filter(ImageFilter.GaussianBlur(5))
    if skew:
        picture = picture.rotate(skew, expand=True, resample=Image.Resampling.BICUBIC, fillcolor="white")
    if rotation:
        picture = picture.rotate(-rotation, expand=True)
    return picture


def encoded(picture, kind="PNG", exif=False):
    data = BytesIO()
    metadata = Image.Exif()
    if exif:
        metadata[270] = "SYNTHETIC_EXIF_DO_NOT_LOG"
    picture.save(data, format=kind, quality=95, exif=metadata)
    return data.getvalue()


def pdf(*, mixed=False, rotation=0, crop=False, pages=1, encrypted=False, text_only=False):
    data = BytesIO()
    document = canvas.Canvas(data, pagesize=(1000, 1100 if mixed or text_only else 600), invariant=1)
    for _ in range(pages):
        if mixed or text_only:
            from reportlab.pdfbase import pdfmetrics
            from reportlab.pdfbase.ttfonts import TTFont
            if "PdfSyntheticVera" not in pdfmetrics.getRegisteredFontNames():
                pdfmetrics.registerFont(TTFont("PdfSyntheticVera", str(FONT)))
            document.setFont("PdfSyntheticVera", 10)
            for x, text in ((40, "Kod"), (100, "Test adı"), (350, "Sonuç")):
                document.drawString(x, 1020, text)
            for x, text in ((40, "P01"), (100, "Metin katmanı"), (350, "2")):
                document.drawString(x, 980, text)
            # Deliberately separate raster table: the full-page render will also
            # contain P01, which must be masked and never duplicated by OCR.
            if mixed:
                document.drawImage(ImageReader(image()), 20, 30, width=960, height=534)
        else:
            document.drawImage(ImageReader(image()), 20, 20, width=960, height=534)
        document.showPage()
    document.save()
    reader = PdfReader(BytesIO(data.getvalue()))
    writer = PdfWriter()
    for page in reader.pages:
        if crop:
            page.cropbox.lower_left = (10, 10)
            page.cropbox.upper_right = (990, float(page.mediabox.height) - 10)
        if rotation:
            page.rotate(rotation)
        writer.add_page(page)
    if encrypted:
        writer.encrypt("synthetic-only", algorithm="AES-256")
    result = BytesIO()
    writer.write(result)
    return result.getvalue()


if __name__ == "__main__":
    root = Path(__file__).resolve().parent.parent / ".work" / "fixtures"
    root.mkdir(parents=True, exist_ok=True)
    (root / "table.png").write_bytes(encoded(image()))
    (root / "table.jpg").write_bytes(encoded(image(), "JPEG", exif=True))
    (root / "scan.pdf").write_bytes(pdf())
    (root / "mixed.pdf").write_bytes(pdf(mixed=True))
    print("Generated 4 reproducible synthetic fixtures")
