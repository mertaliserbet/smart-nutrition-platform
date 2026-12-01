"""Independent synthetic lab layouts; no patient values, names or source images.

Drawing positions and expected fields are inputs, never parser/OCR output.
The holdout variant changes typography, column widths, order and page breaks.
"""
from io import BytesIO
from pathlib import Path

import reportlab
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.pdfgen import canvas

FONT = Path(reportlab.__file__).parent / "fonts" / "Vera.ttf"
pdfmetrics.registerFont(TTFont("ClinicalSyntheticVera", str(FONT)))

ROWS = [
    ("Ferritin Serum", "21,75", "ng/mL", "10 - 80", None),
    ("Vitamin B12 Serum", "531", "pg/mL", "180 - 790", None),
    ("Glukoz Serum", "83.5", "mg/dL", "60 - 110", None),
    ("Sentetik çok satırlı\nölçüm", "<0,05", "mg/L", "0 - 2", None),
    ("WBC Tam Kan", "8,12", "10*3/uL", "3,4 - 9,8", None),
    ("HGB Tam Kan", "10,9", "g/dL", "11 - 15", "*"),
    ("Nitel test", "Negatif", None, None, None),
    ("Eksik sonuç", None, None, None, None),
    ("Belirsiz ayraç", "2,670", "mIU/L", "0,3 - 5,9", None),
    ("Tek taraflı aralık", "71", "mL/min", "> 60", None),
]


def clinical_pdf(style="enabiz", *, holdout=False, rows=None, grid=True, colored=False):
    rows = list(ROWS if rows is None else rows)
    width, height = (900, 1100) if not holdout else (1000, 1200)
    out = BytesIO()
    pdf = canvas.Canvas(out, pagesize=(width, height), invariant=1)
    font = "ClinicalSyntheticVera"
    size = 10 if not holdout else 12
    shift = 0 if not holdout else 35
    # Physical column bounds are independent from label alignment.
    if style == "enabiz":
        order = ["date", "name", "value", "unit", "reference"]
        lefts = [40, 175, 450, 590, 710, 860]
        labels = ["Tarih", "Tahlil", "Sonuç", "Sonuç\nBirimi", "Referans\nDeğeri"]
    elif style == "plain":
        order = ["name", "value", "unit", "reference"]
        lefts = [40, 400, 550, 660, 860]
        labels = ["Test Adı", "Sonuç", "Birim", "Referans Değerleri"]
    else:
        order = ["name", "value", "reference", "unit"]
        lefts = [40, 450, 585, 735, 860]
        labels = ["Test Adi", "Sonuç", "Referans", "Birim"]
    lefts = [x + shift for x in lefts]

    def draw(x, top, text, centered=False):
        pdf.setFont(font, size)
        if centered:
            pdf.drawCentredString(x, height - top, text)
        else:
            pdf.drawString(x, height - top, text)

    def header(top):
        draw(40, 35, "SENTETİK GELİŞTİRME ÖRNEĞİ - GERÇEK KİŞİ DEĞİLDİR")
        if colored:
            pdf.setFillColorRGB(.31, .43, .65)
            pdf.rect(lefts[0], height - top - 20, lefts[-1] - lefts[0], 33, fill=1, stroke=0)
            pdf.setFillColorRGB(1, 1, 1)
        for i, label in enumerate(labels):
            for part, text in enumerate(label.split("\n")):
                draw((lefts[i] + lefts[i + 1]) / 2, top + part * 13 + (6.5 if colored and "\n" not in label else 0), text, True)
        pdf.setFillColorRGB(0, 0, 0)
        if grid:
            pdf.line(lefts[0], height - top + 13, lefts[-1], height - top + 13)
            pdf.line(lefts[0], height - top - 20, lefts[-1], height - top - 20)

    top = 85
    header(top)
    top += 49
    for index, (name, value, unit, reference, flag) in enumerate(rows):
        if index == 4:
            if holdout:
                pdf.showPage()
                header(85)
                top = 134
            else:
                draw(lefts[0], top, "Hematoloji Laboratuvarı")
                top += 45
                if grid:
                    pdf.line(lefts[0], height - top + 20, lefts[-1], height - top + 20)
        values = {"date": "01.12.2026", "name": name, "value": value, "unit": unit, "reference": reference}
        if style == "plain" and flag:
            values["value"] = "H " + (value or "")
        for i, key in enumerate(order):
            content = values[key]
            if content:
                for part, text in enumerate(content.split("\n")):
                    centered = style == "enabiz" or key != "name"
                    draw((lefts[i] + lefts[i + 1]) / 2 if centered else lefts[i] + 3,
                         top + part * 13, text, centered)
        if style == "grouped" and flag:
            draw(lefts[1] - 22, top, flag)
        if grid:
            pdf.line(lefts[0], height - top - 23, lefts[-1], height - top - 23)
        top += 48 if not holdout else 61
    pdf.showPage()
    pdf.save()
    return out.getvalue()
