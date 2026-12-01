"""Known affine transforms only; evidence maps back to the displayed source."""

import math

from .policy import ExtractionError, MAX_RENDER_PIXELS


def inverse(m):
    a, b, c, d, e, f = m
    determinant = a * e - b * d
    if abs(determinant) < 1e-12:
        raise ExtractionError("unsupported_transform")
    return (e / determinant, -b / determinant, (b * f - e * c) / determinant,
            -d / determinant, a / determinant, (d * c - a * f) / determinant)


def point(m, x, y):
    return [m[0] * x + m[1] * y + m[2], m[3] * x + m[4] * y + m[5]]


def rotation(width, height, angle):
    radians = math.radians(angle)
    a, b = round(math.cos(radians), 14), round(math.sin(radians), 14)
    matrix = (a, b, 0, -b, a, 0)
    corners = [point(matrix, x, y) for x in (0, width) for y in (0, height)]
    left, top = min(p[0] for p in corners), min(p[1] for p in corners)
    right, bottom = max(p[0] for p in corners), max(p[1] for p in corners)
    return (a, b, -left, -b, a, -top), (math.ceil(right - left), math.ceil(bottom - top))


def prepare(image, options):
    from PIL import Image
    original = image.size
    # Small phone previews need readable glyphs before recognition. This changes
    # pixels only; the affine map below still returns original source geometry.
    ratio = min(max(1, 1400 / max(original)), math.sqrt(MAX_RENDER_PIXELS / (original[0] * original[1])))
    resized = (max(1, int(original[0] * ratio)), max(1, int(original[1] * ratio)))
    if image.size != resized:
        image = image.resize(resized, Image.Resampling.LANCZOS)
    forward, size = rotation(*image.size, options.rotation + options.deskew)
    if size[0] * size[1] > MAX_RENDER_PIXELS:
        raise ExtractionError("render_limit_exceeded")
    back = inverse(forward)
    if options.rotation or options.deskew:
        image = image.transform(size, Image.Transform.AFFINE, back, resample=Image.Resampling.BICUBIC, fillcolor="white")
    sx, sy = original[0] / resized[0], original[1] / resized[1]
    to_original = (back[0] * sx, back[1] * sx, back[2] * sx,
                   back[3] * sy, back[4] * sy, back[5] * sy)
    return image, to_original


def anchor(polygon, to_original, original_size, page_number):
    if not isinstance(polygon, (list, tuple)) or len(polygon) != 4:
        raise ExtractionError("internal_error")
    points = []
    for item in polygon:
        if len(item) != 2 or not all(math.isfinite(float(v)) for v in item):
            raise ExtractionError("internal_error")
        x, y = point(to_original, *map(float, item))
        points.append([x / original_size[0], y / original_size[1]])
    bounds = [min(p[0] for p in points), min(p[1] for p in points),
              max(p[0] for p in points), max(p[1] for p in points)]
    clipped = any(value < -1e-5 or value > 1 + 1e-5 for value in bounds)
    bounds = [round(min(1, max(0, v)), 8) for v in bounds]
    if bounds[0] >= bounds[2] or bounds[1] >= bounds[3]:
        raise ExtractionError("internal_error")
    return {"pageNumber": page_number, "bbox": bounds}, clipped


def union(anchors):
    boxes = [a["bbox"] for a in anchors]
    return {"pageNumber": anchors[0]["pageNumber"],
            "bbox": [min(b[0] for b in boxes), min(b[1] for b in boxes),
                     max(b[2] for b in boxes), max(b[3] for b in boxes)]}
