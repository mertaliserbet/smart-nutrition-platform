"""Reproducible synthetic PDF generation. No patient or application data.

Coordinates are drawing inputs in points (top origin), not parser measurements.
Run: .venv/Scripts/python -m tests.fixtures
Generated PDFs live in ignored .work/ for local inspection only.
"""

from io import BytesIO
from pathlib import Path

from PIL import Image
import reportlab
from reportlab.lib.utils import ImageReader
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.pdfgen import canvas
from pypdf import PdfReader, PdfWriter

FONT = Path(reportlab.__file__).parent / "fonts" / "Vera.ttf"
pdfmetrics.registerFont(TTFont("SyntheticVera", str(FONT)))
STANDARD = ["testCode", "testName", "rawValue", "rawUnit", "rawReference", "sourceFlag", "dateRaw"]
PERMUTED = ["dateRaw", "testName", "testCode", "rawReference", "rawValue", "rawUnit", "sourceFlag"]
WIDTHS = {"testCode": 60, "testName": 250, "rawValue": 100, "rawUnit": 70,
          "rawReference": 130, "sourceFlag": 50, "dateRaw": 270}
LABELS = {"testCode": "Kod", "testName": "Test adı", "rawValue": "Sonuç", "rawUnit": "Birim",
          "rawReference": "Referans", "sourceFlag": "Bayrak", "dateRaw": "Sonuç tarihi"}


def record(code="T1", name="Şeker ölçümü", value="0", unit="mg/dL", reference="-1 - 2", flag="L", date="29.11.2026", **extra):
    return dict(testCode=code, testName=name, rawValue=value, rawUnit=unit,
                rawReference=reference, sourceFlag=flag, dateRaw=date, **extra)


def build(*specs, encrypted=False):
    buffer = BytesIO()
    c = canvas.Canvas(buffer, pagesize=(1000, 720), invariant=1, pageCompression=1)
    for spec in specs or ({},):
        width, height = spec.get("size", (1000, 720))
        c.setPageSize((width, height))
        c.setFont("SyntheticVera", 9)

        def text(x, top, value):
            c.drawString(x, height - top, value)

        kind = spec.get("kind", "text")
        if kind in ("raster", "mixed"):
            image = Image.new("RGB", (60, 60), "white")
            for i in range(10, 50):
                image.putpixel((i, 30), (20, 20, 20))
            x, y, iw, ih = spec.get("image_box", (40, 40, 140, 140))
            c.drawImage(ImageReader(image), x, y, width=iw, height=ih)
        if kind == "unsupported":
            text(40, 100, "SENTETİK SERBEST METİN: hiçbir onaylı tablo yok")
        if kind in ("text", "mixed"):
            order = spec.get("order", STANDARD)
            positions = {}
            x = 40
            for key in order:
                positions[key] = x
                x += spec.get("widths", {}).get(key, WIDTHS[key])
            if spec.get("comma", True):
                text(40, 60, "Sayı biçimi: virgül")
            labels = {**LABELS, "dateRaw": spec.get("date_header", "Sonuç tarihi")}

            def draw_header(top):
                for key in order:
                    text(positions[key], top, labels[key])

            draw_header(100)
            top = 130
            boundaries = [80, 110]
            for index, row in enumerate(spec.get("rows", [record()])):
                if index in spec.get("repeat", []):
                    draw_header(top)
                    top += 30
                    boundaries.extend([top - 50, top - 20])
                for key in order:
                    raw = row.get(key)
                    if raw is not None:
                        for part, value in enumerate(raw.split("\n")):
                            text(positions[key] + row.get("shift_x", {}).get(key, 0),
                                 top + part * 10 + row.get("shift_y", {}).get(key, 0), value)
                top += 40
                boundaries.append(top - 20)
            if spec.get("ruled", False):
                for y in boundaries:
                    c.line(36, height - y, x - 4, height - y)
                for left in [positions[key] - 4 for key in order] + [x - 4]:
                    c.line(left, height - boundaries[0], left, height - boundaries[-1])
        c.showPage()
    c.save()
    raw = buffer.getvalue()
    if encrypted or any(s.get("rotation") or s.get("crop") or s.get("media_origin") for s in specs):
        reader = PdfReader(BytesIO(raw))
        writer = PdfWriter()
        for page, spec in zip(reader.pages, specs):
            if spec.get("media_origin"):
                x, y = spec["media_origin"]
                width, height = float(page.mediabox.width), float(page.mediabox.height)
                page.mediabox.lower_left = (x, y)
                page.mediabox.upper_right = (x + width, y + height)
            if spec.get("crop"):
                a, b, d, e = spec["crop"]
                page.cropbox.lower_left, page.cropbox.upper_right = (a, b), (d, e)
            if spec.get("rotation"):
                page.rotate(spec["rotation"])
            writer.add_page(page)
        if encrypted:
            writer.encrypt("synthetic-only", algorithm="AES-256")
        out = BytesIO()
        writer.write(out)
        raw = out.getvalue()
    return raw


if __name__ == "__main__":
    root = Path(__file__).resolve().parent.parent / ".work"
    root.mkdir(exist_ok=True)
    samples = {"ruled": build({"ruled": True, "rows": [record(name="Çok satırlı\nölçüm adı"), record(code="T2", value="<0,10")]}),
               "permuted": build({"order": PERMUTED}),
               "rotated-cropped": build({"rotation": 90, "crop": (20, 20, 980, 700)}),
               "mixed": build({}, {"kind": "raster"}, {"kind": "mixed"})}
    for name, data in samples.items():
        (root / (name + ".pdf")).write_bytes(data)
    print(f"Generated {len(samples)} synthetic PDFs")
