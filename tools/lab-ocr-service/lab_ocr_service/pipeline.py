"""Local CPU extraction; all content handling runs inside the isolated worker."""

from dataclasses import asdict
from io import BytesIO
import importlib.metadata
import math
import time

from . import VERSION
from .geometry import anchor, inverse, point, prepare
from .policy import (ExtractionError, MAX_BYTES, MAX_DOCUMENT_RENDER_PIXELS, MAX_IMAGE_PIXELS,
                     MAX_PAGES, MAX_RENDER_PIXELS, MAX_SPANS)
from .u9_adapter import rows_from_ocr, text_pdf


class PaddleEngine:
    def __init__(self):
        began = time.perf_counter()
        from paddleocr import PaddleOCR
        self.pipeline = PaddleOCR(
            text_detection_model_name="PP-OCRv5_mobile_det", text_detection_model_dir="/models/PP-OCRv5_mobile_det",
            text_recognition_model_name="latin_PP-OCRv5_mobile_rec", text_recognition_model_dir="/models/latin_PP-OCRv5_mobile_rec",
            use_doc_orientation_classify=False, use_doc_unwarping=False, use_textline_orientation=False,
            device="cpu", cpu_threads=2, enable_mkldnn=False, text_det_limit_side_len=2048,
            text_det_limit_type="max", text_rec_score_thresh=0.0)
        self.load_seconds = time.perf_counter() - began

    def predict(self, image):
        import numpy as np
        data = np.asarray(image.convert("RGB"))[:, :, ::-1].copy()
        batches = list(self.pipeline.predict(data))
        if len(batches) != 1:
            raise ExtractionError("ocr_unavailable")
        result = batches[0]
        return [{"text": str(text), "score": float(score), "polygon": polygon.tolist()}
                for text, score, polygon in zip(result["rec_texts"], result["rec_scores"], result["rec_polys"])]


def open_image(data):
    from PIL import Image, ImageOps
    try:
        with Image.open(BytesIO(data)) as check:
            if check.format not in ("PNG", "JPEG") or getattr(check, "n_frames", 1) != 1:
                raise ExtractionError("invalid_document")
            if check.width * check.height > MAX_IMAGE_PIXELS:
                raise ExtractionError("pixel_limit_exceeded")
            kind = "image/png" if check.format == "PNG" else "image/jpeg"
            check.verify()
        with Image.open(BytesIO(data)) as source:
            if source.getexif().get(274, 1) not in range(1, 9):
                raise ExtractionError("unsupported_transform")
            source.load()
            # The original displayed image honors EXIF orientation. Remaining EXIF
            # is neither emitted nor logged; correction options map to this display.
            oriented = ImageOps.exif_transpose(source)
            if oriented.mode in ("RGBA", "LA") or "transparency" in oriented.info:
                rgba = oriented.convert("RGBA")
                displayed = Image.new("RGB", rgba.size, "white")
                displayed.paste(rgba, mask=rgba.getchannel("A"))
            else:
                displayed = oriented.convert("RGB")
            displayed.info.clear()
            return displayed, kind
    except ExtractionError:
        raise
    except Image.DecompressionBombError:
        raise ExtractionError("pixel_limit_exceeded") from None
    except Exception:
        raise ExtractionError("invalid_document") from None


def _render(document, index):
    page = document[index]
    try:
        width, height = page.get_size()
        if not all(math.isfinite(x) and x > 0 for x in (width, height)):
            raise ExtractionError("unsupported_transform")
        scale = min(180 / 72, math.sqrt(MAX_RENDER_PIXELS / (width * height)))
        if math.ceil(width * scale) * math.ceil(height * scale) > MAX_RENDER_PIXELS:
            scale *= .999
        bitmap = page.render(scale=scale, draw_annots=False)
        try:
            image = bitmap.to_pil().convert("RGB")
        finally:
            bitmap.close()
        if image.width * image.height > MAX_RENDER_PIXELS:
            raise ExtractionError("render_limit_exceeded")
        return image
    finally:
        page.close()


def _mask_text(image, pdf_page):
    from PIL import ImageDraw
    from lab_pdf_parser.extract import Geometry
    geometry = Geometry(pdf_page)
    drawing = ImageDraw.Draw(image)
    for char in geometry.page.chars:
        if geometry.visible(char):
            left, top, right, bottom = geometry.anchor([char])["bbox"]
            drawing.rectangle((max(0, left * image.width - 1), max(0, top * image.height - 1),
                               min(image.width, right * image.width + 1), min(image.height, bottom * image.height + 1)), fill="white")


def extract_document(data, options, model_lock, engine_factory=PaddleEngine):
    from lab_pdf_parser.models import Extraction
    if not isinstance(data, bytes) or not data:
        raise ExtractionError("invalid_document")
    if len(data) > MAX_BYTES:
        raise ExtractionError("size_limit_exceeded")
    is_pdf = data.startswith(b"%PDF-")
    raster = None
    if is_pdf:
        text = text_pdf(data)  # Reject encryption before any password handler/render.
        mime = "application/pdf"
        page_count = len(text.pages)
    elif data.startswith(b"\x89PNG\r\n\x1a\n") or data.startswith(b"\xff\xd8\xff"):
        raster, mime = open_image(data)
        text = Extraction(pages=[{"pageNumber": 1, "kind": "raster", "route": "ocr_required", "warnings": ["ocr_required"]}])
        page_count = 1
    else:
        raise ExtractionError("invalid_document")
    if page_count > MAX_PAGES:
        raise ExtractionError("page_limit_exceeded")
    result = {"adapterVersion": VERSION, "parserVersion": text.parserVersion,
              "ocrVersion": "paddleocr/" + importlib.metadata.version("paddleocr") + ";paddlepaddle/" + importlib.metadata.version("paddlepaddle"),
              "modelVersion": model_lock["modelVersion"], "mediaType": mime,
              "coverage": "none", "results": [], "pages": [], "warnings": [],
              "metrics": {"modelLoadSeconds": 0, "ocrPages": 0, "textPages": 0, "pageSeconds": [], "renderPixels": 0}}
    engine = None
    reading_transforms = {}
    document = pdf_text = None
    try:
        if is_pdf:
            import pypdfium2 as pdfium
            import pdfplumber
            document = pdfium.PdfDocument(data)
            pdf_text = pdfplumber.open(BytesIO(data), strict_metadata=True)
        drafts = list(text.results)
        for decision in text.pages:
            page_number = decision["pageNumber"]
            page = {"pageNumber": page_number, "kind": decision["kind"], "u9Route": decision["route"],
                    "route": decision["route"], "warnings": list(decision["warnings"]), "ocrSpans": [],
                    "u9Evidence": decision.get("unassociatedEvidence", [])}
            if decision["kind"] == "text":
                result["metrics"]["textPages"] += 1
            if decision["kind"] in ("raster", "mixed"):
                began = time.perf_counter()
                image = _render(document, page_number - 1) if document else raster.copy()
                original_size = image.size
                if decision["kind"] == "mixed":
                    _mask_text(image, pdf_text.pages[page_number - 1])
                working, matrix = prepare(image, options)
                reading_transforms[page_number] = (inverse(matrix), original_size)
                result["metrics"]["renderPixels"] += working.width * working.height
                if result["metrics"]["renderPixels"] > MAX_DOCUMENT_RENDER_PIXELS:
                    raise ExtractionError("render_limit_exceeded")
                if engine is None:
                    try:
                        engine = engine_factory()
                    except Exception:
                        raise ExtractionError("ocr_unavailable") from None
                    result["metrics"]["modelLoadSeconds"] = round(engine.load_seconds, 6)
                raw = engine.predict(working)
                if len(raw) > MAX_SPANS:
                    raise ExtractionError("content_limit_exceeded")
                tokens = []
                for index, item in enumerate(raw):
                    content = item["text"]
                    if not content.strip():
                        continue
                    if "\0" in content or len(content) > 2000 or not math.isfinite(item["score"]) or not 0 <= item["score"] <= 1:
                        raise ExtractionError("content_limit_exceeded")
                    original_anchor, clipped = anchor(item["polygon"], matrix, original_size, page_number)
                    polygon = item["polygon"]
                    token = {"index": index, "text": content, "score": item["score"],
                             "workingPolygon": polygon, "workingBox": [min(p[0] for p in polygon), min(p[1] for p in polygon),
                                                                         max(p[0] for p in polygon), max(p[1] for p in polygon)],
                             "sourceAnchor": original_anchor, "warnings": ["anchor_clipped"] if clipped else []}
                    tokens.append(token)
                rows, warnings = rows_from_ocr(tokens, working.size, page_number)
                drafts.extend(rows)
                page["ocrSpans"] = [{key: value for key, value in token.items() if key not in ("workingBox", "projectionCenter")} for token in tokens]
                page["workingToOriginal"] = list(matrix)
                page["originalSize"] = list(original_size)
                page["workingSize"] = list(working.size)
                page["warnings"] = sorted(set([w for w in page["warnings"] if w != "ocr_required"] + warnings))
                page["route"] = ("parsed" if not page["warnings"] else "partial") if rows else "unsupported"
                result["metrics"]["ocrPages"] += 1
                result["metrics"]["pageSeconds"].append(round(time.perf_counter() - began, 6))
                working.close()
                image.close()
            result["pages"].append(page)
        def reading_order(row):
            number = row.sourceAnchors[0]["pageNumber"]
            if number not in reading_transforms:
                return number, row.position, 0, row.source
            forward, original = reading_transforms[number]
            points = []
            for item in row.sourceAnchors:
                left, top, right, bottom = item["bbox"]
                points.extend(point(forward, x * original[0], y * original[1])
                              for x in (left, right) for y in (top, bottom))
            # Order in the corrected reading frame, while keeping ALL source
            # evidence in the original display frame. Rotated columns must not
            # reorder rows according to glyph-height jitter in source Y.
            return number, min(p[1] for p in points), min(p[0] for p in points), row.source

        drafts.sort(key=reading_order)
        if len(drafts) > 1000:
            raise ExtractionError("content_limit_exceeded")
        for index, row in enumerate(drafts):
            row.position = index
        result["results"] = [asdict(row) for row in drafts]
        result["coverage"] = ("complete" if all(p["route"] == "parsed" for p in result["pages"]) else "partial") if drafts else "none"
        result["warnings"] = sorted({w for p in result["pages"] for w in p["warnings"]})
        return result
    finally:
        if document is not None:
            document.close()
        if pdf_text is not None:
            pdf_text.close()
        if raster is not None:
            raster.close()
