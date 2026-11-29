"""Local run: .venv/Scripts/python -B serve.py (loopback, one gateway process)."""

import logging
import os
from pathlib import Path
import secrets

os.environ["OTEL_SDK_DISABLED"] = "true"

import uvicorn
from lab_ocr_service.runner import DockerRunner
from lab_ocr_service.service import create_app


def main():
    root = Path(__file__).resolve().parent
    private = root / ".work"
    private.mkdir(exist_ok=True)
    key_file = private / "service.key"
    if not key_file.exists():
        with open(key_file, "x", encoding="ascii") as stream:
            stream.write(secrets.token_hex(32))
        if os.name != "nt":
            key_file.chmod(0o600)
    key = key_file.read_text(encoding="ascii").strip()
    logging.disable(logging.CRITICAL)
    app = create_app(DockerRunner(root), key)
    # Access/body/exception logs and proxy-header trust are disabled. For private
    # non-loopback deployment, terminate TLS at the ASGI listener and supply its
    # verified scheme; this local launcher intentionally binds only loopback.
    uvicorn.run(app, host="127.0.0.1", port=8097, workers=1, access_log=False,
                log_config=None, proxy_headers=False, server_header=False, date_header=False)


if __name__ == "__main__":
    main()
