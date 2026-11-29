"""Byte-only entry point. Each call uses a bounded, secret-free child process.

Concurrency is two children per importing host process, not a distributed quota.
No PDF temporary files are created. U10 must provide OS/account/network isolation;
Python audit hooks are defense in depth, not an OS security boundary.
"""

from dataclasses import dataclass, field
import os
from pathlib import Path
import subprocess
import sys
import threading
import time

import psutil

from .limits import WindowsJob
from .models import Extraction, decode

ROOT = Path(__file__).resolve().parent.parent
_CAPACITY = threading.BoundedSemaphore(2)


@dataclass(frozen=True)
class Limits:
    timeout_seconds: float = 15
    cpu_seconds: int = 10
    memory_bytes: int = 512 * 1024 * 1024
    output_bytes: int = 2 * 1024 * 1024
    max_bytes: int = 20 * 1024 * 1024
    max_pages: int = 20

    def valid(self):
        return (0 < self.timeout_seconds <= 15 and 1 <= self.cpu_seconds <= 10 and
                1024 * 1024 <= self.memory_bytes <= 512 * 1024 * 1024 and
                1 <= self.output_bytes <= 2 * 1024 * 1024 and
                1 <= self.max_bytes <= 20 * 1024 * 1024 and 1 <= self.max_pages <= 20)


@dataclass
class ParseOutcome:
    extraction: Extraction | None = None
    error_code: str | None = None
    metrics: dict = field(default_factory=dict)


def _run(command, data, limits, cancel_event):
    began = time.monotonic()
    child = None
    job = None
    threads = []
    output = bytearray()
    overflow = threading.Event()
    write_failed = threading.Event()
    metrics = {"peakRssBytes": 0, "cpuSeconds": 0, "outputBytes": 0,
               "memoryEnforcement": "windows_job" if os.name == "nt" else "rlimit_as",
               "cpuEnforcement": "windows_job" if os.name == "nt" else "rlimit_cpu",
               "concurrencyScope": "host_process", "temporaryFilesCreated": 0}
    code = None
    try:
        env = {key: os.environ[key] for key in ("SystemRoot", "SYSTEMROOT", "WINDIR") if key in os.environ}
        child = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                 cwd=ROOT, env=env, creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
        if os.name == "nt":
            job = WindowsJob(child, limits.memory_bytes, limits.cpu_seconds)
        observed = psutil.Process(child.pid)

        def write():
            try:
                child.stdin.write(data)
                child.stdin.close()
            except (OSError, ValueError):
                write_failed.set()

        def read():
            try:
                while True:
                    chunk = child.stdout.read(4096)
                    if not chunk:
                        break
                    if len(output) + len(chunk) > limits.output_bytes:
                        overflow.set()
                        break
                    output.extend(chunk)
            except (OSError, ValueError):
                pass

        threads = [threading.Thread(target=write, daemon=True), threading.Thread(target=read, daemon=True)]
        for thread in threads:
            thread.start()
        while True:
            if cancel_event is not None and cancel_event.is_set():
                code = "processing_cancelled"
                break
            if time.monotonic() - began >= limits.timeout_seconds:
                code = "processing_timeout"
                break
            if overflow.is_set():
                code = "output_limit_exceeded"
                break
            try:
                processes = [observed] + observed.children(recursive=True)
                rss = 0
                cpu_seconds = 0
                for process in processes:
                    memory = process.memory_info()
                    rss += max(memory.rss, getattr(memory, "peak_wset", 0))
                    cpu = process.cpu_times()
                    cpu_seconds += cpu.user + cpu.system
                metrics["peakRssBytes"] = max(metrics["peakRssBytes"], rss)
                metrics["cpuSeconds"] = max(metrics["cpuSeconds"], cpu_seconds)
                if rss > limits.memory_bytes:
                    code = "memory_limit_exceeded"
                    break
                if metrics["cpuSeconds"] > limits.cpu_seconds:
                    code = "cpu_limit_exceeded"
                    break
            except psutil.Error:
                pass
            if child.poll() is not None:
                break
            time.sleep(.01)
        if code is not None:
            return ParseOutcome(error_code=code, metrics=metrics)
        for thread in threads:
            thread.join(timeout=max(.01, limits.timeout_seconds - (time.monotonic() - began)))
        if overflow.is_set():
            return ParseOutcome(error_code="output_limit_exceeded", metrics=metrics)
        if child.returncode != 0 or write_failed.is_set():
            return ParseOutcome(error_code="worker_failed", metrics=metrics)
        import json
        payload = json.loads(output)
        if "errorCode" in payload:
            allowed = {"invalid_document", "encrypted_document", "page_limit_exceeded", "content_limit_exceeded",
                       "unsupported_page_geometry", "field_limit_exceeded", "result_limit_exceeded",
                       "memory_limit_exceeded", "internal_error"}
            return ParseOutcome(error_code=payload["errorCode"] if payload["errorCode"] in allowed else "internal_error", metrics=metrics)
        return ParseOutcome(extraction=decode(bytes(output)), metrics=metrics)
    except Exception:
        return ParseOutcome(error_code="resource_limits_unavailable" if child is not None and job is None and os.name == "nt" else "internal_error", metrics=metrics)
    finally:
        if job is not None:
            job.close()  # Reap the redirector AND interpreter before joining pipes.
        if child is not None:
            if child.poll() is None:
                child.kill()
            child.wait()
            for thread in threads:
                thread.join(timeout=1)
            for pipe in (child.stdin, child.stdout):
                try:
                    pipe.close()
                except (OSError, ValueError):
                    pass
        metrics["wallSeconds"] = round(time.monotonic() - began, 6)
        metrics["outputBytes"] = len(output)


def parse_pdf(data: bytes, *, limits: Limits | None = None, cancel_event: threading.Event | None = None) -> ParseOutcome:
    limits = limits or Limits()
    if not isinstance(data, bytes) or not limits.valid():
        return ParseOutcome(error_code="invalid_input")
    if cancel_event is not None and cancel_event.is_set():
        return ParseOutcome(error_code="processing_cancelled")
    if not data:
        return ParseOutcome(error_code="invalid_document")
    if len(data) > limits.max_bytes:
        return ParseOutcome(error_code="size_limit_exceeded")
    if not _CAPACITY.acquire(blocking=False):
        return ParseOutcome(error_code="capacity_exceeded")
    try:
        command = [sys.executable, "-I", "-B", str(ROOT / "lab_pdf_parser" / "worker.py"),
                   str(limits.memory_bytes), str(limits.cpu_seconds), str(limits.max_pages), str(limits.max_bytes)]
        return _run(command, data, limits, cancel_event)
    finally:
        _CAPACITY.release()
