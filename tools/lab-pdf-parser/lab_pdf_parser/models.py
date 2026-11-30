"""Internal evidence only: no HTTP DTO, identities, jobs or clinical decisions."""

from dataclasses import asdict, dataclass, field
from decimal import Decimal
import json

PARSER_VERSION = "lab-pdf-text/0.1.0"


@dataclass
class LabResultDraft:
    position: int
    testCode: str | None = None
    testName: str | None = None
    rawValue: str | None = None
    value: Decimal | None = None
    comparator: str | None = None
    rawUnit: str | None = None
    unit: str | None = None
    rawReference: str | None = None
    referenceLow: Decimal | None = None
    referenceHigh: Decimal | None = None
    sourceFlag: str | None = None
    flag: str = "unknown"
    sourceDate: str | None = None
    sourceAt: str | None = None
    dateRaw: str | None = None
    dateKind: str = "unknown"
    source: str = "pdf_text"
    reviewStatus: str = "pending_review"
    reviewReason: str | None = None
    warnings: list[str] = field(default_factory=list)
    sourceAnchors: list[dict] = field(default_factory=list)
    # Every physical line and cell is retained even when semantic association fails.
    rawCells: list[dict] = field(default_factory=list)


@dataclass
class Extraction:
    parserVersion: str = PARSER_VERSION
    coverage: str = "none"  # complete / partial / none; never a persisted job state
    results: list[LabResultDraft] = field(default_factory=list)
    pages: list[dict] = field(default_factory=list)
    warnings: list[str] = field(default_factory=list)


def encode(value) -> bytes:
    # Local wire decimals are lossless strings. U11 must explicitly map to Decimal.
    return json.dumps(asdict(value) if hasattr(value, "__dataclass_fields__") else value,
                      default=lambda x: str(x) if isinstance(x, Decimal) else None,
                      ensure_ascii=True, allow_nan=False, separators=(",", ":")).encode()


def decode(data: bytes) -> Extraction:
    payload = json.loads(data)
    rows = []
    for row in payload.pop("results"):
        for key in ("value", "referenceLow", "referenceHigh"):
            if row[key] is not None:
                row[key] = Decimal(row[key])
        rows.append(LabResultDraft(**row))
    return Extraction(results=rows, **payload)
