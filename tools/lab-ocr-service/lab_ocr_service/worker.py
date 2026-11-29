"""Private binary stdin protocol: 4-byte JSON option length, options, document."""

from decimal import Decimal
import json
import logging
import os
from pathlib import Path
import resource
import signal
import sys
import time


def audit(event, args):
    if event.startswith(("socket.", "subprocess.", "urllib.", "http.client.")) or event in ("os.system", "os.posix_spawn", "os.exec"):
        raise PermissionError("external_io_disabled")
    if event == "open":
        path, mode, flags = args
        writing = (isinstance(mode, str) and any(c in mode for c in "wax+")) or flags & (os.O_WRONLY | os.O_RDWR | os.O_CREAT | os.O_TRUNC)
        if writing and not isinstance(path, int) and not Path(os.fsdecode(path)).resolve().is_relative_to(Path("/work")):
            raise PermissionError("filesystem_write_disabled")


def main():
    began = time.monotonic()
    # Native Paddle/PDF libraries may write directly to fd 1/2. Keep only the
    # private output descriptor; never forward diagnostic/exception text.
    output_fd = os.dup(1)
    null = os.open(os.devnull, os.O_WRONLY)
    os.dup2(null, 1)
    os.dup2(null, 2)
    os.close(null)
    logging.disable(logging.CRITICAL)
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    resource.setrlimit(resource.RLIMIT_CPU, (300, 300))
    signal.alarm(240)  # Independent kernel wall deadline, including startup.
    try:
        from lab_ocr_service.policy import ExtractionError, ERROR_CODES, MAX_BYTES, MAX_OUTPUT, Options
        from lab_ocr_service.integrity import verify_models, verify_packages, verify_u9
        if os.getuid() == 0 or Path("/sys/class/net/eth0").exists():
            raise ExtractionError("isolation_unavailable")
        verify_u9("/u9", "/app/u9.lock.json")
        verify_packages("/app/dependencies.worker.lock.json")
        model_lock = verify_models("/models", "/app/models.lock.json")
        # Paddle's trusted import probes libc with ldd. Complete that startup
        # before accepting ANY document bytes, still under OS/cgroup/network
        # isolation. After this point even subprocess probes are denied.
        import_began = time.monotonic()
        input_fd = os.dup(0)
        empty_input = os.open(os.devnull, os.O_RDONLY)
        os.dup2(empty_input, 0)
        os.close(empty_input)
        try:
            import paddle
            import paddleocr
        finally:
            os.dup2(input_fd, 0)
            os.close(input_fd)
        import_seconds = time.monotonic() - import_began
        sys.addaudithook(audit)
        size_bytes = sys.stdin.buffer.read(4)
        if len(size_bytes) != 4:
            raise ExtractionError("invalid_options")
        length = int.from_bytes(size_bytes, "big")
        if not 0 < length <= 4096:
            raise ExtractionError("invalid_options")
        options = Options.parse(json.loads(sys.stdin.buffer.read(length)))
        data = sys.stdin.buffer.read(MAX_BYTES + 1)
        from lab_ocr_service.pipeline import extract_document
        result = extract_document(data, options, model_lock)
        metrics = result["metrics"]
        metrics["runtimeImportSeconds"] = round(import_seconds, 6)
        metrics["workerWallSeconds"] = round(time.monotonic() - began, 6)
        metrics["peakRssBytes"] = resource.getrusage(resource.RUSAGE_SELF).ru_maxrss * 1024
        metrics["cpuSeconds"] = round(resource.getrusage(resource.RUSAGE_SELF).ru_utime + resource.getrusage(resource.RUSAGE_SELF).ru_stime, 6)
        try:
            metrics["cgroupMemoryPeakBytes"] = int(Path("/sys/fs/cgroup/memory.peak").read_text())
        except (OSError, ValueError):
            metrics["cgroupMemoryPeakBytes"] = None
        encoded = json.dumps(result, ensure_ascii=True, allow_nan=False,
                             default=lambda v: str(v) if isinstance(v, Decimal) else None, separators=(",", ":")).encode()
        if len(encoded) > MAX_OUTPUT:
            raise ExtractionError("output_limit_exceeded")
    except BaseException as exc:
        from lab_ocr_service.policy import ExtractionError, ERROR_CODES
        code = str(exc) if isinstance(exc, ExtractionError) and str(exc) in ERROR_CODES else "internal_error"
        encoded = json.dumps({"errorCode": code}).encode()
    try:
        view = memoryview(encoded)
        while view:
            view = view[os.write(output_fd, view):]
    finally:
        os.close(output_fd)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
