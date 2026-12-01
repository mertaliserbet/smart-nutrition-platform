"""Conservative lexical parsing; no reference evaluation or unit mapping."""

from datetime import date, datetime
from decimal import Decimal, InvalidOperation
import re

COMPARATORS = {"<": "less_than", "<=": "less_than_or_equal", "≤": "less_than_or_equal",
               ">": "greater_than", ">=": "greater_than_or_equal", "≥": "greater_than_or_equal",
               "=": "equal"}
NUMBER = re.compile(r"[+-]?(?:\d+(?:[.,]\d+)?|[.,]\d+)(?:[eE][+-]?\d+)?\Z")


def number(raw: str, comma: bool, ambiguous_grouping=False) -> tuple[Decimal | None, str | None]:
    if not NUMBER.fullmatch(raw):
        return None, "unparsed_number"
    if "," in raw and not comma:
        return None, "decimal_context_missing"
    if ambiguous_grouping and re.fullmatch(r"[+-]?[1-9]\d{0,2},\d{3}", raw):
        return None, "ambiguous_separator"
    if "e" not in raw.lower() and re.fullmatch(r"[+-]?\d{1,3}[.,]\d{3}", raw):
        # Even in a comma context the opposite separator is never guessed.
        if "." in raw or not comma:
            return None, "ambiguous_separator"
    try:
        value = Decimal(raw.replace(",", "."))
        if not value.is_finite() or abs(value.adjusted()) > 1000 or len(value.as_tuple().digits) > 200:
            return None, "number_capacity_exceeded"
        return value, None
    except (InvalidOperation, ValueError):
        return None, "unparsed_number"


def parse_fields(row, comma: bool, date_kind: str, ambiguous_grouping=False) -> None:
    if row.rawValue:
        content = row.rawValue
        source = re.fullmatch(r"\s*(H\+?|L\+?|N|\*)\s*([<>≤≥=]?[+-]?[\d.,]+)\s*", content)
        if source and not row.sourceFlag:
            row.sourceFlag, content = source.groups()
        match = re.fullmatch(r"\s*(<=|>=|≤|≥|<|>|=)?\s*(.*?)\s*", content)
        comparator, raw = match.groups()
        if NUMBER.fullmatch(raw):
            row.value, warning = number(raw, comma, ambiguous_grouping)
            if warning:
                row.warnings.append(warning)
            row.comparator = COMPARATORS.get(comparator, "equal") if row.value is not None or comparator else None
        elif comparator:
            row.comparator = COMPARATORS[comparator]
            row.warnings.append("unparsed_number")
        elif re.search(r"\d", raw):
            row.warnings.append("unparsed_number")
    else:
        row.warnings.append("missing_value")
    if row.rawReference:
        # Only unconditional two-sided ranges. One-sided/subgroup text stays raw.
        match = re.fullmatch(r"\s*([+-]?[\d.,]+(?:[eE][+-]?\d+)?)\s*[-–]\s*([+-]?[\d.,]+(?:[eE][+-]?\d+)?)\s*", row.rawReference)
        if match:
            low, low_warning = number(match[1], comma, ambiguous_grouping)
            high, high_warning = number(match[2], comma, ambiguous_grouping)
            if low is not None and high is not None and low <= high:
                row.referenceLow, row.referenceHigh = low, high
            else:
                row.warnings.append("ambiguous_reference")
        else:
            row.warnings.append("unparsed_reference")
    if row.dateRaw:
        row.dateKind = date_kind
        try:
            if re.fullmatch(r"\d{4}-\d{2}-\d{2}", row.dateRaw):
                row.sourceDate = date.fromisoformat(row.dateRaw).isoformat()
            elif re.fullmatch(r"\d{2}\.\d{2}\.\d{4}", row.dateRaw):
                row.sourceDate = datetime.strptime(row.dateRaw, "%d.%m.%Y").date().isoformat()
            elif re.fullmatch(r"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(?::\d{2}(?:\.\d{1,6})?)?(?:Z|[+-]\d{2}:\d{2})", row.dateRaw):
                datetime.fromisoformat(row.dateRaw.replace("Z", "+00:00"))
                row.sourceAt = row.dateRaw
            else:
                row.warnings.append("date_precision_or_offset_unknown")
        except ValueError:
            row.warnings.append("invalid_date")
