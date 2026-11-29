"""Setup only: record PyPI wheel hashes/licenses. Never imported by the service."""

import argparse
import email
import hashlib
import json
from pathlib import Path
import urllib.request
import zipfile


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("platform", choices=["linux", "windows"])
    options = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    packages = []
    for wheel in sorted((root / ".packages" / options.platform).glob("*.whl")):
        with zipfile.ZipFile(wheel) as archive:
            metadata = email.message_from_bytes(archive.read(next(n for n in archive.namelist() if n.endswith(".dist-info/METADATA"))))
            name, version = metadata["Name"], metadata["Version"]
            source = f"https://pypi.org/pypi/{name}/{version}/json"
            with urllib.request.urlopen(source, timeout=40) as response:
                registry = json.load(response)
            published = next(item for item in registry["urls"] if item["filename"] == wheel.name)
            digest = sha(wheel.read_bytes())
            if digest != published["digests"]["sha256"]:
                raise RuntimeError("wheel_hash_mismatch")
            notices = {}
            for name_in_zip in archive.namelist():
                if not name_in_zip.endswith(("/", ".py", ".pyc", ".so", ".dll")) and any(t in name_in_zip.lower() for t in ("license", "licence", "copying", "notice")):
                    data = archive.read(name_in_zip)
                    try:
                        text, encoding = data.decode("utf-8"), "utf-8"
                    except UnicodeDecodeError:
                        text, encoding = data.decode("latin-1"), "latin-1"
                    notices[name_in_zip] = {"text": text, "encoding": encoding, "sha256": sha(data)}
            expression = metadata["License-Expression"] or registry["info"].get("license_expression")
            license_value = metadata["License"] or registry["info"].get("license")
            classifiers = [c for c in metadata.get_all("Classifier", []) if c.startswith("License")]
            if not (notices or expression or license_value or classifiers):
                raise RuntimeError("license_metadata_missing: " + name)
            packages.append({"name": name, "version": version, "filename": wheel.name, "sha256": digest,
                             "url": published["url"], "metadataSource": source,
                             "licenseExpression": expression, "license": license_value,
                             "licenseClassifiers": classifiers, "licenseFiles": notices})
            print(name, version, "verified", flush=True)
    if not packages:
        raise RuntimeError("no_wheels")
    suffix = "worker" if options.platform == "linux" else "gateway"
    lock = {"platform": "linux_x86_64" if options.platform == "linux" else "win_amd64",
            "python": "3.12.14", "packages": packages}
    (root / f"dependencies.{suffix}.lock.json").write_bytes((json.dumps(lock, ensure_ascii=True, indent=2) + "\n").encode())
    lines = [f"{p['name']}=={p['version']} --hash=sha256:{p['sha256']}" for p in packages]
    (root / f"requirements-{suffix}.lock").write_bytes(("\n".join(lines) + "\n").encode())


if __name__ == "__main__":
    main()
