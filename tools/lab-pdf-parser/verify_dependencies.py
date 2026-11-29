"""Offline verification: python -B verify_dependencies.py [--wheels]."""

import hashlib
import importlib.metadata
import json
from pathlib import Path
import platform
import sys
import zipfile


def main():
    root = Path(__file__).resolve().parent
    lock = json.loads((root / "dependencies.lock.json").read_text(encoding="utf-8"))
    assert platform.python_version() == lock["python"]["version"], "python_version_mismatch"
    assert platform.python_implementation() == lock["python"]["implementation"], "python_implementation_mismatch"
    assert sys.platform == "win32" and platform.machine() == "AMD64", "platform_not_locked"
    assert hashlib.sha256(Path(sys._base_executable).read_bytes()).hexdigest() == lock["python"]["executableSha256"], "python_binary_mismatch"
    for filename, digest in lock["python"]["runtimeFiles"].items():
        assert hashlib.sha256((Path(sys._base_executable).parent / filename).read_bytes()).hexdigest() == digest, "python_runtime_mismatch"
    for package in lock["packages"]:
        assert importlib.metadata.version(package["name"]) == package["version"], "package_version_mismatch"
        assert package["licenseFiles"], "license_missing"
        for entry in package["licenseFiles"].values():
            assert hashlib.sha256(entry["text"].encode(entry["encoding"])).hexdigest() == entry["sha256"], "license_hash_mismatch"
        if "--wheels" in sys.argv:
            wheel = root / ".packages" / package["filename"]
            assert hashlib.sha256(wheel.read_bytes()).hexdigest() == package["sha256"], "wheel_hash_mismatch"
            with zipfile.ZipFile(wheel) as archive:
                for name, entry in package["licenseFiles"].items():
                    assert hashlib.sha256(archive.read(name)).hexdigest() == entry["sha256"], "wheel_license_mismatch"
    # The synthetic font comes from the hash-locked ReportLab wheel.
    import reportlab
    font = Path(reportlab.__file__).parent / "fonts" / "Vera.ttf"
    assert hashlib.sha256(font.read_bytes()).hexdigest() == lock["fixtureFontSha256"], "fixture_font_mismatch"
    print(f"Verified CPython {platform.python_version()}, {len(lock['packages'])} locked packages, license notices and synthetic font")


if __name__ == "__main__":
    main()
