"""Shared PDF field rules with direct OCR geometry and original evidence."""

from .policy import ExtractionError


def text_pdf(data):
    from lab_pdf_parser.extract import ParseFailure, extract
    try:
        return extract(data)
    except ParseFailure as exc:
        code = str(exc)
        if code in ("field_limit_exceeded", "content_limit_exceeded", "result_limit_exceeded"):
            raise ExtractionError("content_limit_exceeded") from None
        if code not in ("encrypted_document", "page_limit_exceeded", "unsupported_page_geometry"):
            code = "invalid_document"
        raise ExtractionError("unsupported_transform" if code == "unsupported_page_geometry" else code) from None
    except Exception:
        raise ExtractionError("invalid_document") from None


def rows_from_ocr(tokens, working_size, page_number):
    from .table_layout import extract_rows
    return extract_rows(tokens, working_size, page_number)
