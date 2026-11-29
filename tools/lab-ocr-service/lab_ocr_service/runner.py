"""Host supervisor. No unisolated fallback and no caller-supplied paths/URLs."""

from contextlib import contextmanager
import json
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import threading
import time
import uuid

from .integrity import verify_models, verify_u9
from .policy import ERROR_CODES, ExtractionError, MAX_BYTES, MAX_OUTPUT, Options

ROOT = Path(__file__).resolve().parent.parent


class DockerRunner:
    def __init__(self, root=ROOT):
        self.root = Path(root).resolve()
        self.u9 = self.root.parent / "lab-pdf-parser"
        self.docker = shutil.which("docker")
        self.work = self.root / ".work" / "runs"
        self.work.mkdir(parents=True, exist_ok=True)
        self.lock_file = self.work.parent / "capacity.lock"

    def ready(self):
        verify_models(self.root / ".models", self.root / "models.lock.json")
        verify_u9(self.u9, self.root / "u9.lock.json")
        if not self.docker:
            raise ExtractionError("isolation_unavailable")
        try:
            lock = json.loads((self.root / "runtime.lock.json").read_bytes())
            local = self.root / ".work" / "runtime-image.json"
            if local.exists():
                candidate = json.loads(local.read_bytes())
                expected_inventory = hashlib.sha256(json.dumps(lock["inventory"], sort_keys=True).encode()).hexdigest()
                if candidate["inventorySha256"] != expected_inventory or not candidate["imageId"].startswith("sha256:"):
                    raise ExtractionError("isolation_unavailable")
                lock["imageId"] = candidate["imageId"]
            inspected = subprocess.run([self.docker, "image", "inspect", lock["imageId"]], capture_output=True,
                                       timeout=10, creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
            image = json.loads(inspected.stdout)[0]
            if inspected.returncode or image["Id"] != lock["imageId"] or image["Config"]["User"] != "10001:10001" or image["Os"] != "linux" or image["Config"].get("Entrypoint") != ["python", "-B", "/app/lab_ocr_service/worker.py"]:
                raise ExtractionError("isolation_unavailable")
            return lock
        except ExtractionError:
            raise
        except Exception:
            raise ExtractionError("isolation_unavailable") from None

    @contextmanager
    def reserve(self):
        # One slot across all gateway instances sharing this configured task root.
        stream = open(self.lock_file, "a+b")
        try:
            if os.name == "nt":
                import msvcrt
                stream.seek(0, 2)
                if stream.tell() == 0:
                    stream.write(b"0")
                    stream.flush()
                stream.seek(0)
                try:
                    msvcrt.locking(stream.fileno(), msvcrt.LK_NBLCK, 1)
                except OSError:
                    raise ExtractionError("capacity_exceeded") from None
            else:
                import fcntl
                try:
                    fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
                except OSError:
                    raise ExtractionError("capacity_exceeded") from None
            yield
        finally:
            stream.close()

    def command(self, lock, name, temporary):
        args = [self.docker, "run", "--pull", "never", "--rm", "--init", "--name", name, "--label", "smart-nutrition.task=u10",
                "--network", "none", "--ipc", "none", "--read-only", "--user", "10001:10001", "--cap-drop", "ALL",
                "--security-opt", "no-new-privileges", "--memory", str(lock["limits"]["memoryBytes"]),
                "--memory-swap", str(lock["limits"]["memoryBytes"]), "--cpus", str(lock["limits"]["cpus"]),
                "--pids-limit", "64", "--ulimit", "core=0", "--ulimit", "cpu=" + str(lock["limits"]["cpuSeconds"]),
                "--log-driver", "none", "-i"]

        def mount(source, target, readonly=True):
            args.extend(["--mount", f"type=bind,source={source},target={target}" + (",readonly" if readonly else "")])

        mount(self.root / "lab_ocr_service", "/app/lab_ocr_service")
        for filename in ("models.lock.json", "u9.lock.json", "dependencies.worker.lock.json"):
            mount(self.root / filename, "/app/" + filename)
        mount(self.u9 / "lab_pdf_parser", "/u9/lab_pdf_parser")
        mount(self.root / ".models", "/models")
        mount(temporary, "/work", False)
        args.append(lock["imageId"])
        return args

    def extract(self, data, options=None, cancel=None):
        try:
            with self.reserve():
                return self.run_reserved(data, options or Options(), cancel or threading.Event())
        except ExtractionError:
            raise
        except Exception:
            raise ExtractionError("internal_error") from None

    def run_reserved(self, data, options, cancel):
        if not isinstance(data, bytes) or not data:
            raise ExtractionError("invalid_document")
        if len(data) > MAX_BYTES:
            raise ExtractionError("size_limit_exceeded")
        if cancel.is_set():
            raise ExtractionError("processing_cancelled")
        began = time.monotonic()
        lock = self.ready()
        name = "lab-ocr-u10-" + uuid.uuid4().hex
        child = None
        threads = []
        output = bytearray()
        overflow = threading.Event()
        protocol = json.dumps({"rotation": options.rotation, "deskew": options.deskew}, separators=(",", ":")).encode()
        payload = len(protocol).to_bytes(4, "big") + protocol + data
        flags = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
        with tempfile.TemporaryDirectory(prefix="run-", dir=self.work) as directory:
            temporary = Path(directory).resolve()
            if not temporary.is_relative_to(self.work):
                raise ExtractionError("isolation_unavailable")
            try:
                child = subprocess.Popen(self.command(lock, name, temporary), stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                         stderr=subprocess.DEVNULL, creationflags=flags)

                def write():
                    try:
                        child.stdin.write(payload)
                        child.stdin.close()
                    except (OSError, ValueError):
                        pass

                def read():
                    try:
                        while chunk := child.stdout.read(8192):
                            if len(output) + len(chunk) > MAX_OUTPUT:
                                overflow.set()
                                # Keep draining/discarding until termination so
                                # Docker's attach stream cannot block removal.
                                continue
                            output.extend(chunk)
                    except (OSError, ValueError):
                        pass

                threads = [threading.Thread(target=write, daemon=True), threading.Thread(target=read, daemon=True)]
                for thread in threads:
                    thread.start()
                while child.poll() is None:
                    if cancel.is_set():
                        raise ExtractionError("processing_cancelled")
                    if time.monotonic() - began > lock["limits"]["wallSeconds"]:
                        raise ExtractionError("processing_timeout")
                    if overflow.is_set():
                        raise ExtractionError("output_limit_exceeded")
                    time.sleep(.025)
                for thread in threads:
                    thread.join(timeout=2)
                if overflow.is_set():
                    raise ExtractionError("output_limit_exceeded")
                if child.returncode:
                    raise ExtractionError("ocr_unavailable")
                try:
                    result = json.loads(output)
                except Exception:
                    raise ExtractionError("internal_error") from None
                if "errorCode" in result:
                    raise ExtractionError(result["errorCode"] if result["errorCode"] in ERROR_CODES else "internal_error")
                if result.get("coverage") not in ("none", "partial", "complete"):
                    raise ExtractionError("internal_error")
                result["metrics"]["hostWallSeconds"] = round(time.monotonic() - began, 6)
                result["metrics"]["outputBytes"] = len(output)
                return result
            except ExtractionError:
                raise
            except Exception:
                raise ExtractionError("internal_error") from None
            finally:
                # The CLI is not the container. Always explicitly reap our own
                # unpredictable name, including timeout/disconnect/KeyboardInterrupt.
                cleanup_failed = False
                try:
                    # Disconnect attach BEFORE asking the daemon to remove the
                    # container. Backpressure must not hold the daemon open.
                    if child is not None:
                        if child.poll() is None:
                            child.kill()
                        child.wait(timeout=10)
                        for thread in threads:
                            thread.join(timeout=2)
                        for pipe in (child.stdin, child.stdout):
                            try:
                                pipe.close()
                            except (OSError, ValueError):
                                pass
                except (OSError, subprocess.SubprocessError):
                    cleanup_failed = True
                try:
                    subprocess.run([self.docker, "rm", "--force", name], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                   timeout=15, creationflags=flags)
                except (OSError, subprocess.SubprocessError):
                    cleanup_failed = True
                if cleanup_failed:
                    raise ExtractionError("isolation_unavailable") from None
