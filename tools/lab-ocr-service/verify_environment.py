"""Offline checks: python -B verify_environment.py [--wheels] [--image]."""

import argparse
import hashlib
import importlib.metadata
import json
from pathlib import Path
import platform
import subprocess
import tempfile
import zipfile

from lab_ocr_service.integrity import verify_models, verify_u9
from lab_ocr_service.runner import DockerRunner


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--wheels", action="store_true")
    parser.add_argument("--image", action="store_true")
    options = parser.parse_args()
    root = Path(__file__).resolve().parent
    assert platform.python_version() == "3.12.14", "python_version_mismatch"
    counts = {}
    for name, directory in (("worker", "linux"), ("gateway", "windows")):
        lock = json.loads((root / f"dependencies.{name}.lock.json").read_bytes())
        counts[name] = len(lock["packages"])
        for package in lock["packages"]:
            if name == "gateway":
                assert importlib.metadata.version(package["name"]) == package["version"], "gateway_version_mismatch"
            for notice in package["licenseFiles"].values():
                assert hashlib.sha256(notice["text"].encode(notice["encoding"])).hexdigest() == notice["sha256"], "license_hash_mismatch"
            if options.wheels:
                wheel = root / ".packages" / directory / package["filename"]
                assert hashlib.sha256(wheel.read_bytes()).hexdigest() == package["sha256"], "wheel_hash_mismatch"
                with zipfile.ZipFile(wheel) as archive:
                    for path, notice in package["licenseFiles"].items():
                        assert hashlib.sha256(archive.read(path)).hexdigest() == notice["sha256"], "wheel_license_mismatch"
    models = verify_models(root / ".models", root / "models.lock.json")
    for model in models["models"]:
        assert hashlib.sha256(model["licenseEvidence"].encode()).hexdigest() == model["licenseEvidenceSha256"], "model_license_mismatch"
    assert hashlib.sha256(models["licenseText"].encode()).hexdigest() == models["licenseTextSha256"], "model_license_mismatch"
    verify_u9(root.parent / "lab-pdf-parser", root / "u9.lock.json")
    if options.image:
        runner = DockerRunner(root)
        runtime = runner.ready()
        with runner.reserve(), tempfile.TemporaryDirectory(dir=runner.work) as directory:
            import uuid
            name = "lab-ocr-u10-verify-" + uuid.uuid4().hex
            command = runner.command(runtime, name, Path(directory))
            command[-1:-1] = ["--entrypoint", "python"]
            code = "from lab_ocr_service.integrity import verify_packages; verify_packages('/app/dependencies.worker.lock.json'); print('verified')"
            checked = subprocess.run(command + ["-B", "-c", code], capture_output=True, timeout=30)
            assert checked.returncode == 0 and checked.stdout.strip() == b"verified", "worker_package_mismatch"
    print(f"Verified {counts['worker']} Linux worker / {counts['gateway']} Windows gateway packages, model publisher hashes/licenses, U9 source" + (", immutable image" if options.image else ""))


if __name__ == "__main__":
    main()
