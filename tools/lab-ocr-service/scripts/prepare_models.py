"""Setup only: --record pins official model revisions; runtime has no downloader."""

import argparse
import hashlib
import json
from pathlib import Path
import urllib.request

ROOT = Path(__file__).resolve().parent.parent
NAMES = ("PP-OCRv5_mobile_det", "latin_PP-OCRv5_mobile_rec")
FILES = ("inference.json", "inference.pdiparams", "inference.yml")


def sha(data):
    return hashlib.sha256(data).hexdigest()


def get(url, limit):
    request = urllib.request.Request(url, headers={"User-Agent": "smart-nutrition-model-setup"})
    with urllib.request.urlopen(request, timeout=45) as response:
        raw = response.read(limit + 1)
        length = response.headers.get("Content-Length")
    if len(raw) > limit or (length is not None and len(raw) != int(length)):
        raise RuntimeError("model_transfer_incomplete")
    return raw


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--record", action="store_true")
    options = parser.parse_args()
    path = ROOT / "models.lock.json"
    if options.record and path.exists():
        raise SystemExit("model_lock_already_exists")
    lock = None if options.record else json.loads(path.read_bytes())
    models = []
    for name in NAMES:
        previous = next(m for m in lock["models"] if m["name"] == name) if lock else None
        api = "https://huggingface.co/api/models/PaddlePaddle/" + name
        if previous:
            api += "/revision/" + previous["revision"]
        metadata = json.loads(get(api + "?blobs=true", 512 * 1024))
        revision = metadata["sha"]
        if metadata.get("cardData", {}).get("license") != "apache-2.0":
            raise SystemExit("model_license_not_verified")
        base = f"https://huggingface.co/PaddlePaddle/{name}/resolve/{revision}/"
        target = ROOT / ".models" / name
        target.mkdir(parents=True, exist_ok=True)
        hashes, published = {}, {}
        for filename in FILES:
            entry = next(f for f in metadata["siblings"] if f["rfilename"] == filename)
            raw = get(base + filename + "?download=true", 80 * 1024 * 1024)
            digest = sha(raw)
            lfs = entry.get("lfs", {}).get("sha256")
            if lfs:
                if digest != lfs:
                    raise SystemExit("publisher_model_hash_mismatch")
            else:
                blob = hashlib.sha1(b"blob " + str(len(raw)).encode() + b"\0" + raw).hexdigest()
                if blob != entry["blobId"]:
                    raise SystemExit("publisher_model_blob_mismatch")
            if previous and digest != previous["files"][filename]:
                raise SystemExit("model_file_hash_mismatch")
            hashes[filename] = digest
            published[filename] = {"url": base + filename, "lfsSha256": lfs, "gitBlobSha1": entry["blobId"]}
            (target / filename).write_bytes(raw)
            print(name, filename, "publisher hash verified", flush=True)
        card_url = f"https://huggingface.co/PaddlePaddle/{name}/raw/{revision}/README.md"
        card = get(card_url, 256 * 1024)
        if b"license: apache-2.0" not in card:
            raise SystemExit("model_license_not_verified")
        models.append({"name": name, "revision": revision, "source": base,
                       "publishedFiles": published, "files": hashes, "license": "Apache-2.0",
                       "licenseSource": card_url, "licenseEvidenceSha256": sha(card), "licenseEvidence": card.decode()})
    if options.record:
        source = "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/v3.7.0/LICENSE"
        license_bytes = get(source, 64 * 1024)
        record = {"schemaVersion": 1, "models": models, "licenseTextSource": source,
                  "licenseTextSha256": sha(license_bytes), "licenseText": license_bytes.decode(),
                  "languageSource": "https://www.paddleocr.ai/latest/en/version3.x/pipeline_usage/OCR.html",
                  "language": "tr", "automaticFallback": False,
                  "modelVersion": "ppocr-v5-latin/" + sha(json.dumps([m["files"] for m in models], sort_keys=True).encode())}
        path.write_bytes((json.dumps(record, ensure_ascii=True, indent=2) + "\n").encode())


if __name__ == "__main__":
    main()
