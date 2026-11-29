"""Offline integrity only. No model fallback, network or model discovery."""

import hashlib
import importlib.metadata
import json
from pathlib import Path
import sys

from .policy import ExtractionError


def file_sha(path):
    digest = hashlib.sha256()
    with open(path, "rb") as stream:
        while chunk := stream.read(1024 * 1024):
            digest.update(chunk)
    return digest.hexdigest()


def verify_models(root, lock_path):
    try:
        lock = json.loads(Path(lock_path).read_bytes())
        if {m["name"] for m in lock["models"]} != {"PP-OCRv5_mobile_det", "latin_PP-OCRv5_mobile_rec"}:
            raise ExtractionError("model_incompatible")
        for model in lock["models"]:
            target = Path(root) / model["name"]
            if not target.is_dir():
                raise ExtractionError("model_missing")
            actual = {p.name for p in target.iterdir() if p.is_file()}
            if actual != set(model["files"]):
                raise ExtractionError("model_missing")
            for name, expected in model["files"].items():
                if Path(name).name != name or (target / name).is_symlink():
                    raise ExtractionError("model_incompatible")
                if file_sha(target / name) != expected:
                    raise ExtractionError("model_hash_mismatch")
        return lock
    except ExtractionError:
        raise
    except FileNotFoundError:
        raise ExtractionError("model_missing") from None
    except Exception:
        raise ExtractionError("model_incompatible") from None


def verify_u9(root, lock_path):
    try:
        lock = json.loads(Path(lock_path).read_bytes())
        for name, expected in lock["files"].items():
            path = Path(root) / name
            if not path.resolve().is_relative_to(Path(root).resolve()) or path.is_symlink():
                raise ExtractionError("source_dependency_mismatch")
            canonical = hashlib.sha256(path.read_bytes().replace(b"\r\n", b"\n")).hexdigest()
            if canonical != expected:
                raise ExtractionError("source_dependency_mismatch")
        if sys.version_info[:3] != (3, 12, 14):
            raise ExtractionError("source_dependency_mismatch")
        return lock
    except Exception:
        raise ExtractionError("source_dependency_mismatch") from None


def verify_packages(lock_path):
    try:
        lock = json.loads(Path(lock_path).read_bytes())
        for package in lock["packages"]:
            if importlib.metadata.version(package["name"]) != package["version"]:
                raise ExtractionError("model_incompatible")
    except Exception:
        raise ExtractionError("model_incompatible") from None
