from dataclasses import replace
import io
import logging
from pathlib import Path
import subprocess
import sys
import threading
import time
import unittest
from unittest.mock import patch

from lab_pdf_parser import Limits, parse_pdf
from lab_pdf_parser.models import encode
from lab_pdf_parser.runner import ROOT, _CAPACITY, _run
from .fixtures import build


class SecurityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.data = build({})

    def test_invalid_encrypted_and_no_empty_password_attempt(self):
        for data, code in ((b"", "invalid_document"), (b"%PDF-1.7\nSYNTHETIC_SENSITIVE", "invalid_document"),
                           (b"%PDF-1.7\nSYNTHETIC_SENSITIVE\n%%EOF", "invalid_document"),
                           (build({}, encrypted=True), "encrypted_document")):
            out = parse_pdf(data)
            self.assertEqual(code, out.error_code)
            self.assertIsNone(out.extraction)
        # Empty-password encryption also rejected; never accepted as plaintext.
        from io import BytesIO
        from pypdf import PdfReader, PdfWriter
        writer = PdfWriter()
        writer.append(PdfReader(BytesIO(self.data)))
        writer.encrypt("", owner_password="synthetic-owner", algorithm="AES-256")
        buffer = BytesIO()
        writer.write(buffer)
        self.assertEqual("encrypted_document", parse_pdf(buffer.getvalue()).error_code)

    def test_byte_and_page_boundaries(self):
        self.assertEqual("size_limit_exceeded", parse_pdf(b"x" * (20 * 1024 * 1024 + 1)).error_code)
        self.assertEqual("invalid_document", parse_pdf(b"x" * (20 * 1024 * 1024)).error_code)
        self.assertIsNone(parse_pdf(build(*({} for _ in range(20)))).error_code)
        self.assertEqual("page_limit_exceeded", parse_pdf(build(*({} for _ in range(21)))).error_code)

    def test_encryption_is_rejected_before_password_handler(self):
        from pdfminer.pdfdocument import PDFDocument
        from lab_pdf_parser.extract import ParseFailure, extract
        attempted = []

        def forbidden(*args):
            attempted.append(True)
            raise AssertionError("password_handler_called")

        with patch.dict(PDFDocument.security_handler_registry, {i: forbidden for i in (1, 2, 4, 5)}, clear=True):
            with self.assertRaisesRegex(ParseFailure, "^encrypted_document$"):
                extract(build({}, encrypted=True))
        self.assertEqual([], attempted)

    def test_no_user_paths_urls_or_extra_limits(self):
        for value in ("https://example.test/health.pdf", "C:/private.pdf", Path("x"), bytearray(b"x")):
            self.assertEqual("invalid_input", parse_pdf(value).error_code)
        self.assertEqual("invalid_input", parse_pdf(self.data, limits=replace(Limits(), max_pages=21)).error_code)

    def test_output_limit_and_next_call_releases_capacity(self):
        result = parse_pdf(self.data, limits=replace(Limits(), output_bytes=50))
        self.assertEqual("output_limit_exceeded", result.error_code)
        self.assertLessEqual(result.metrics["outputBytes"], 50)
        self.assertIsNone(parse_pdf(self.data).error_code)

    def test_timeout_cancellation_and_no_temporary_artifacts(self):
        def contents():
            return {str(p) for p in ROOT.rglob("*") if p.is_file() and ".venv" not in p.parts and ".packages" not in p.parts and "__pycache__" not in p.parts}
        before = contents()
        limits = replace(Limits(), timeout_seconds=.15)
        command = [sys.executable, "-I", "-B", "-c", "import time; time.sleep(5)"]
        result = _run(command, b"", limits, None)
        self.assertEqual("processing_timeout", result.error_code)
        self.assertLess(result.metrics["wallSeconds"], 2)
        cancel = threading.Event()
        timer = threading.Timer(.15, cancel.set)
        timer.start()
        try:
            result = _run(command, b"", Limits(), cancel)
        finally:
            timer.cancel()
        self.assertEqual("processing_cancelled", result.error_code)
        self.assertLess(result.metrics["wallSeconds"], 2)
        self.assertEqual(before, contents())
        self.assertEqual("processing_cancelled", parse_pdf(self.data, cancel_event=cancel).error_code)

    def test_keyboard_interrupt_also_reaps_child(self):
        # Cancellation through KeyboardInterrupt follows the runner's finally path.
        from lab_pdf_parser import runner
        real_popen = subprocess.Popen
        children = []

        def spawn(*args, **kwargs):
            child = real_popen(*args, **kwargs)
            children.append(child)
            return child

        with patch.object(runner.subprocess, "Popen", side_effect=spawn), patch.object(runner.time, "sleep", side_effect=KeyboardInterrupt):
            with self.assertRaises(KeyboardInterrupt):
                parse_pdf(self.data)
        self.assertTrue(children)
        self.assertIsNotNone(children[0].poll())
        self.assertIsNone(parse_pdf(self.data).error_code)

    def test_concurrency_is_bounded_and_slot_is_not_leaked(self):
        self.assertTrue(_CAPACITY.acquire(False))
        self.assertTrue(_CAPACITY.acquire(False))
        try:
            self.assertEqual("capacity_exceeded", parse_pdf(self.data).error_code)
        finally:
            _CAPACITY.release()
            _CAPACITY.release()
        self.assertIsNone(parse_pdf(self.data).error_code)

    def test_child_environment_discards_application_secrets(self):
        command = [sys.executable, "-I", "-B", "-c", "import os,sys; sys.exit(1) if 'USER_JWT_SYNTHETIC' in os.environ else sys.stdout.write('{\"errorCode\":\"invalid_document\"}')"]
        with patch.dict("os.environ", {"USER_JWT_SYNTHETIC": "SYNTHETIC_SECRET"}):
            result = _run(command, b"", Limits(), None)
        self.assertEqual("invalid_document", result.error_code)
        self.assertNotIn(b"SYNTHETIC_SECRET", encode(result))

    def test_error_and_logs_never_contain_pdf_or_exception_text(self):
        stream = io.StringIO()
        handler = logging.StreamHandler(stream)
        logging.getLogger().addHandler(handler)
        try:
            out = parse_pdf(b"%PDF-1.7\nSYNTHETIC_HEALTH_VALUE_98765\n%%EOF")
            command = [sys.executable, "-I", "-B", "-c", "import sys; print('SYNTHETIC_HEALTH_VALUE_98765',file=sys.stderr); raise ValueError('SYNTHETIC_HEALTH_VALUE_98765')"]
            crash = _run(command, b"", Limits(), None)
        finally:
            logging.getLogger().removeHandler(handler)
        self.assertEqual("worker_failed", crash.error_code)
        self.assertNotIn(b"SYNTHETIC_HEALTH", encode(out) + encode(crash) + stream.getvalue().encode())

    def test_worker_denies_network_process_and_file_writes(self):
        script = """import sys
from lab_pdf_parser.worker import prohibit_external_io
sys.addaudithook(prohibit_external_io)
import socket
try:
    socket.socket()
except PermissionError:
    pass
else:
    raise AssertionError('socket allowed')
try:
    open('.work/forbidden.txt', 'w')
except PermissionError:
    pass
else:
    raise AssertionError('write allowed')
try:
    import subprocess
    subprocess.run([sys.executable, '-c', 'pass'])
except PermissionError:
    pass
else:
    raise AssertionError('process allowed')
"""
        result = subprocess.run([sys.executable, "-B", "-c", script], cwd=ROOT, capture_output=True)
        self.assertEqual(0, result.returncode, result.stderr.decode())
        self.assertFalse((ROOT / ".work" / "forbidden.txt").exists())

    def test_cpu_and_memory_limits_stop_adversarial_child(self):
        for script, limits in (("while True: pass", replace(Limits(), cpu_seconds=1, timeout_seconds=4)),
                               ("x=[]\nwhile True: x.append(bytearray(8*1024*1024))", replace(Limits(), memory_bytes=64*1024*1024, timeout_seconds=4))):
            result = _run([sys.executable, "-I", "-B", "-c", script], b"", limits, None)
            self.assertIn(result.error_code, ("worker_failed", "cpu_limit_exceeded", "memory_limit_exceeded"))
            self.assertLess(result.metrics["wallSeconds"], 4)
            if limits.cpu_seconds == 1:
                self.assertGreater(result.metrics["cpuSeconds"], .25)

    def test_resource_metrics_and_local_cli(self):
        out = parse_pdf(self.data)
        self.assertIsNone(out.error_code)
        self.assertGreater(out.metrics["peakRssBytes"], 0)
        self.assertGreater(out.metrics["outputBytes"], 0)
        self.assertEqual(0, out.metrics["temporaryFilesCreated"])
        cli = subprocess.run([sys.executable, "-B", "-m", "lab_pdf_parser"], input=self.data, cwd=ROOT, capture_output=True)
        self.assertEqual(0, cli.returncode, cli.stderr.decode())
        self.assertEqual(b"", cli.stderr)
        self.assertIn(b'"parserVersion":"lab-pdf-text/0.1.0"', cli.stdout)
        unsupported = subprocess.run([sys.executable, "-B", "-m", "lab_pdf_parser"], input=build({"kind": "raster"}), cwd=ROOT, capture_output=True)
        self.assertEqual(1, unsupported.returncode)
        partial = subprocess.run([sys.executable, "-B", "-m", "lab_pdf_parser"], input=build({}, {"kind": "raster"}), cwd=ROOT, capture_output=True)
        self.assertEqual(2, partial.returncode)


if __name__ == "__main__":
    unittest.main()
