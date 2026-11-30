"""Real Docker/OS boundary tests. Explicit opt-in; absence never counts as pass."""

from dataclasses import replace
import json
import os
from pathlib import Path
import subprocess
import tempfile
import threading
import unittest
from unittest.mock import patch
import uuid

from lab_ocr_service.policy import ExtractionError, MAX_BYTES, Options
from lab_ocr_service.runner import DockerRunner, ROOT
from .fixtures import encoded, image, pdf


@unittest.skipUnless(os.environ.get("LAB_OCR_REAL") == "1", "real OS/container tests require LAB_OCR_REAL=1")
class IsolationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.runner = DockerRunner()
        cls.lock = cls.runner.ready()  # Fail rather than skip if opted-in models are missing.

    def test_os_network_privileges_readonly_and_cgroup_limits(self):
        runner = self.runner
        with runner.reserve(), tempfile.TemporaryDirectory(dir=runner.work) as directory:
            name = "lab-ocr-u10-probe-" + uuid.uuid4().hex
            args = runner.command(self.lock, name, Path(directory))
            args[-1:-1] = ["--entrypoint", "python"]
            script = '''import json,os,pathlib,socket
blocked=False
try:
 socket.create_connection(('1.1.1.1',443),timeout=.5)
except OSError:
 blocked=True
readonly=[]
for p in ['/app/lab_ocr_service/forbidden','/models/forbidden','/tmp/forbidden','/dev/shm/forbidden']:
 try:
  open(p,'w').close()
  readonly.append(False)
 except OSError:
  readonly.append(True)
pathlib.Path('/work/probe').write_bytes(b'synthetic-only')
status=pathlib.Path('/proc/self/status').read_text()
print(json.dumps({'uid':os.getuid(),'networkBlocked':blocked,'interfaces':os.listdir('/sys/class/net'),'readonly':readonly,'capsZero':'CapEff:\\t0000000000000000' in status,'noNewPrivileges':'NoNewPrivs:\\t1' in status,'memoryMax':int(pathlib.Path('/sys/fs/cgroup/memory.max').read_text()),'cpuMax':pathlib.Path('/sys/fs/cgroup/cpu.max').read_text().split(),'pidsMax':int(pathlib.Path('/sys/fs/cgroup/pids.max').read_text()),'secretForwarded':'USER_JWT_SYNTHETIC' in os.environ}))
'''
            try:
                with patch.dict("os.environ", {"USER_JWT_SYNTHETIC": "SYNTHETIC_SECRET_NOT_FOR_WORKER"}):
                    result = subprocess.run(args + ["-B", "-c", script], capture_output=True, timeout=30)
                self.assertEqual(0, result.returncode)
                proof = json.loads(result.stdout)
                self.assertEqual(10001, proof["uid"])
                self.assertTrue(proof["networkBlocked"])
                self.assertEqual(["lo"], proof["interfaces"])
                self.assertEqual([True, True, True, True], proof["readonly"])
                self.assertTrue(proof["capsZero"])
                self.assertTrue(proof["noNewPrivileges"])
                self.assertFalse(proof["secretForwarded"])
                self.assertEqual(self.lock["limits"]["memoryBytes"], proof["memoryMax"])
                self.assertEqual(self.lock["limits"]["cpus"], int(proof["cpuMax"][0]) / int(proof["cpuMax"][1]))
                self.assertEqual(64, proof["pidsMax"])
            finally:
                subprocess.run([runner.docker, "rm", "--force", name], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

    def test_real_timeout_cancellation_and_owned_cleanup(self):
        runner = self.runner
        before = set(runner.work.iterdir())
        data = encoded(image())
        limited = {**self.lock, "limits": {**self.lock["limits"], "wallSeconds": .2}}
        with patch.object(runner, "ready", return_value=limited):
            with self.assertRaisesRegex(ExtractionError, "^processing_timeout$"):
                runner.extract(data)
        self.assertEqual(before, set(runner.work.iterdir()))
        cancel = threading.Event()
        timer = threading.Timer(.3, cancel.set)
        timer.start()
        try:
            with self.assertRaisesRegex(ExtractionError, "^processing_cancelled$"):
                runner.extract(data, cancel=cancel)
        finally:
            timer.cancel()
        self.assertEqual(before, set(runner.work.iterdir()))
        with runner.reserve():
            pass
        listing = subprocess.check_output([runner.docker, "ps", "-aq", "--filter", "name=lab-ocr-u10-"]).decode().strip()
        self.assertEqual("", listing)

    def test_real_limits_corruption_encryption_and_safe_errors(self):
        cases = [(b"%PDF-1.7\nSYNTHETIC_SENSITIVE_8675309\n%%EOF", "invalid_document"),
                 (pdf(encrypted=True), "encrypted_document"),
                 (pdf(pages=21), "page_limit_exceeded")]
        for data, expected in cases:
            with self.subTest(expected=expected):
                with self.assertRaises(ExtractionError) as found:
                    self.runner.extract(data)
                self.assertEqual(expected, str(found.exception))
                self.assertNotIn("SYNTHETIC_SENSITIVE", str(found.exception))
        with self.assertRaisesRegex(ExtractionError, "^size_limit_exceeded$"):
            self.runner.extract(b"x" * (MAX_BYTES + 1))

    def test_capacity_applies_across_host_processes(self):
        script = "from lab_ocr_service.runner import DockerRunner; from lab_ocr_service.policy import ExtractionError\ntry:\n with DockerRunner().reserve(): print('acquired')\nexcept ExtractionError as e: print(str(e))"
        import sys
        with self.runner.reserve():
            blocked = subprocess.run([sys.executable, "-B", "-c", script], cwd=ROOT, capture_output=True, text=True, timeout=10)
            self.assertEqual("capacity_exceeded", blocked.stdout.strip())
        released = subprocess.run([sys.executable, "-B", "-c", script], cwd=ROOT, capture_output=True, text=True, timeout=10)
        self.assertEqual("acquired", released.stdout.strip())

    def test_output_flood_is_bounded_and_cleaned(self):
        runner = self.runner
        command = runner.command
        before = set(runner.work.iterdir())

        def noisy(*args, **kwargs):
            params = command(*args, **kwargs)
            params[-1:-1] = ["--entrypoint", "python"]
            return params + ["-c", "import os\nfor i in range(256): os.write(1,b'X'*65536)"]

        with patch.object(runner, "command", side_effect=noisy):
            with self.assertRaisesRegex(ExtractionError, "^output_limit_exceeded$"):
                runner.extract(encoded(image()))
        self.assertEqual(before, set(runner.work.iterdir()))
        with runner.reserve():
            pass


@unittest.skipUnless(os.environ.get("LAB_OCR_REAL") == "1", "real HTTP/container tests require LAB_OCR_REAL=1")
class HttpIsolationTests(unittest.TestCase):
    def setUp(self):
        import socket
        import time
        import uvicorn
        from lab_ocr_service.service import create_app
        self.runner = DockerRunner()
        self.runner.ready()
        self.key = "b" * 64  # Explicit synthetic service identity for this test only.
        self.socket = socket.socket()
        self.socket.bind(("127.0.0.1", 0))
        self.socket.listen()
        self.port = self.socket.getsockname()[1]
        app = create_app(self.runner, self.key)
        self.server = uvicorn.Server(uvicorn.Config(app, access_log=False, log_config=None, log_level="critical",
                                                 proxy_headers=False, lifespan="off"))
        self.thread = threading.Thread(target=self.server.run, kwargs={"sockets": [self.socket]}, daemon=True)
        self.thread.start()
        deadline = time.monotonic() + 10
        while not self.server.started and time.monotonic() < deadline:
            time.sleep(.02)
        self.assertTrue(self.server.started)
        self.url = f"http://127.0.0.1:{self.port}"

    def tearDown(self):
        self.server.should_exit = True
        self.thread.join(timeout=15)
        self.socket.close()
        self.assertFalse(self.thread.is_alive())

    def test_real_authenticated_http_and_no_metadata_or_exception_logs(self):
        import httpx
        import io
        import logging
        captured = io.StringIO()
        handler = logging.StreamHandler(captured)
        logging.getLogger().addHandler(handler)
        try:
            with httpx.Client(trust_env=False, timeout=180) as client:
                self.assertEqual(401, client.get(self.url + "/internal/ready").status_code)
                ready = client.get(self.url + "/internal/ready", headers={"x-service-key": self.key})
                self.assertEqual({"ready": True}, ready.json())
                result = client.post(self.url + "/internal/extractions", headers={"x-service-key": self.key, "content-type": "image/jpeg"},
                                     content=encoded(image(), "JPEG", exif=True))
                self.assertEqual(200, result.status_code)
                self.assertEqual(5, len(result.json()["results"]))
                self.assertNotIn("SYNTHETIC_EXIF", result.text)
                invalid = client.post(self.url + "/internal/extractions", headers={"x-service-key": self.key, "content-type": "application/pdf"},
                                      content=b"%PDF-1.7\nSYNTHETIC_HEALTH_SECRET_345678\n%%EOF")
                self.assertEqual(422, invalid.status_code)
                self.assertEqual({"errorCode": "invalid_document"}, invalid.json())
        finally:
            logging.getLogger().removeHandler(handler)
        for secret in ("SYNTHETIC_EXIF", "SYNTHETIC_HEALTH_SECRET", self.key):
            self.assertNotIn(secret, captured.getvalue())

    def test_disconnect_stops_real_container_and_capacity_is_not_released_early(self):
        import httpx
        import socket
        import time
        captured_names = []
        began = threading.Event()
        command = self.runner.command

        def observe(*args, **kwargs):
            captured_names.append(args[1])
            began.set()
            return command(*args, **kwargs)

        before = set(self.runner.work.iterdir())
        data = encoded(image())
        connection = socket.create_connection(("127.0.0.1", self.port), timeout=10)
        try:
            with patch.object(self.runner, "command", side_effect=observe):
                headers = f"POST /internal/extractions HTTP/1.1\r\nHost: 127.0.0.1\r\nX-Service-Key: {self.key}\r\nContent-Type: image/png\r\nContent-Length: {len(data)}\r\n\r\n".encode()
                connection.sendall(headers + data)
                self.assertTrue(began.wait(timeout=10))
                deadline = time.monotonic() + 10
                running = False
                while time.monotonic() < deadline:
                    inspected = subprocess.run([self.runner.docker, "inspect", captured_names[0]], capture_output=True)
                    if inspected.returncode == 0 and json.loads(inspected.stdout)[0]["State"]["Running"]:
                        running = True
                        break
                    time.sleep(.05)
                self.assertTrue(running)
                busy = httpx.post(self.url + "/internal/extractions", headers={"x-service-key": self.key, "content-type": "image/png"},
                                  content=data, timeout=10, trust_env=False)
                self.assertEqual(429, busy.status_code)
                connection.close()
                deadline = time.monotonic() + 15
                while set(self.runner.work.iterdir()) != before and time.monotonic() < deadline:
                    time.sleep(.1)
                self.assertEqual(before, set(self.runner.work.iterdir()))
                inspected = subprocess.run([self.runner.docker, "inspect", captured_names[0]], capture_output=True)
                self.assertNotEqual(0, inspected.returncode)
                with self.runner.reserve():
                    pass
        finally:
            connection.close()


if __name__ == "__main__":
    unittest.main()
