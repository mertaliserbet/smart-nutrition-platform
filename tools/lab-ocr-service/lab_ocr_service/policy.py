from dataclasses import dataclass
import math

MAX_BYTES = 20 * 1024 * 1024
MAX_PAGES = 20
MAX_IMAGE_PIXELS = 40_000_000
MAX_RENDER_PIXELS = 4_000_000
MAX_DOCUMENT_RENDER_PIXELS = 80_000_000
MAX_OUTPUT = 8 * 1024 * 1024
MAX_SPANS = 10000


class ExtractionError(Exception):
    """Only allowlisted technical codes cross the worker boundary."""


@dataclass(frozen=True)
class Options:
    rotation: int = 0
    deskew: float = 0

    @classmethod
    def parse(cls, value):
        if not isinstance(value, dict) or set(value) - {"rotation", "deskew"}:
            raise ExtractionError("invalid_options")
        rotation, deskew = value.get("rotation", 0), value.get("deskew", 0)
        if type(rotation) is not int or rotation not in (0, 90, 180, 270):
            raise ExtractionError("unsupported_transform")
        if type(deskew) not in (int, float) or not math.isfinite(deskew) or abs(deskew) > 8:
            raise ExtractionError("unsupported_transform")
        return cls(rotation, float(deskew))


ERROR_CODES = {"invalid_document", "encrypted_document", "size_limit_exceeded", "page_limit_exceeded",
               "pixel_limit_exceeded", "render_limit_exceeded", "unsupported_transform", "invalid_options",
               "model_missing", "model_hash_mismatch", "model_incompatible", "source_dependency_mismatch",
               "output_limit_exceeded", "content_limit_exceeded", "ocr_unavailable", "internal_error",
               "processing_timeout", "processing_cancelled", "capacity_exceeded", "isolation_unavailable"}
