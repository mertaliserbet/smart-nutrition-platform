"""Small authenticated extraction transport, separate from /api/v1 contracts."""

import asyncio
import hmac
import ipaddress
import threading

from fastapi import FastAPI, Request
from fastapi.responses import JSONResponse

from .policy import ERROR_CODES, ExtractionError, MAX_BYTES, Options


def response(code, status):
    return JSONResponse({"errorCode": code}, status_code=status,
                        headers={"Cache-Control": "no-store", "X-Content-Type-Options": "nosniff"})


class PrivateBoundary:
    """Pure ASGI: do not wrap receive or consume client-disconnect messages."""

    def __init__(self, app, service_key):
        self.app, self.service_key = app, service_key

    async def __call__(self, scope, receive, send):
        if scope["type"] == "websocket":
            await send({"type": "websocket.close", "code": 1008})
            return
        if scope["type"] != "http":
            await self.app(scope, receive, send)
            return
        request = Request(scope)

        async def reject(code, status):
            await response(code, status)(scope, receive, send)

        try:
            peer = ipaddress.ip_address(request.client.host)
        except (ValueError, AttributeError):
            return await reject("private_transport_required", 403)
        if not (peer.is_loopback or peer.is_private):
            return await reject("private_transport_required", 403)
        if not peer.is_loopback and scope.get("scheme") != "https":
            return await reject("tls_required", 403)
        values = request.headers.getlist("x-service-key")
        if len(values) != 1 or not values[0].isascii() or not hmac.compare_digest(values[0], self.service_key):
            return await reject("invalid_service_identity", 401)
        if "authorization" in request.headers or "origin" in request.headers:
            return await reject("unsupported_transport", 400)
        started = False

        async def safe_send(message):
            nonlocal started
            if message["type"] == "http.response.start":
                started = True
                headers = [(k, v) for k, v in message.get("headers", []) if k.lower() not in (b"cache-control", b"x-content-type-options")]
                message = {**message, "headers": headers + [(b"cache-control", b"no-store"), (b"x-content-type-options", b"nosniff")]}
            await send(message)

        try:
            await self.app(scope, receive, safe_send)
        except Exception:
            if not started:
                await reject("internal_error", 500)


def create_app(runner, service_key):
    if not isinstance(service_key, str) or len(service_key) != 64 or any(c not in "0123456789abcdef" for c in service_key):
        raise ValueError("invalid_service_identity")
    app = FastAPI(docs_url=None, redoc_url=None, openapi_url=None, debug=False)
    app.add_middleware(PrivateBoundary, service_key=service_key)

    @app.get("/internal/ready")
    async def ready():
        try:
            await asyncio.to_thread(runner.ready)
            return {"ready": True}
        except Exception:
            return JSONResponse({"ready": False, "errorCode": "ocr_unavailable"}, status_code=503)

    @app.post("/internal/extractions")
    async def extraction(request: Request):
        if set(request.query_params) - {"rotation", "deskew"} or any(len(request.query_params.getlist(k)) != 1 for k in request.query_params):
            return response("invalid_options", 400)
        try:
            options = Options.parse({key: int(value) if key == "rotation" else float(value) for key, value in request.query_params.items()})
        except (ExtractionError, ValueError):
            return response("invalid_options", 400)
        mime = request.headers.get("content-type", "").lower()
        if mime not in ("application/pdf", "image/png", "image/jpeg"):
            return response("unsupported_media_type", 415)
        if "content-disposition" in request.headers:
            return response("unsupported_transport", 400)
        try:
            lengths = request.headers.getlist("content-length")
            if len(lengths) > 1 or (lengths and int(lengths[0]) < 0):
                return response("invalid_document", 400)
            if lengths and int(lengths[0]) > MAX_BYTES:
                return response("size_limit_exceeded", 413)
        except ValueError:
            return response("invalid_document", 400)
        cancel = threading.Event()
        task = None
        lease = None
        try:
            lease = runner.reserve()
            lease.__enter__()
            raw = bytearray()
            async with asyncio.timeout(15):
                async for chunk in request.stream():
                    if len(raw) + len(chunk) > MAX_BYTES:
                        return response("size_limit_exceeded", 413)
                    raw.extend(chunk)
            if not raw:
                return response("invalid_document", 422)
            actual = "application/pdf" if raw.startswith(b"%PDF-") else "image/png" if raw.startswith(b"\x89PNG\r\n\x1a\n") else "image/jpeg" if raw.startswith(b"\xff\xd8\xff") else None
            if actual != mime:
                return response("invalid_document", 422)
            task = asyncio.create_task(asyncio.to_thread(runner.run_reserved, bytes(raw), options, cancel))
            while not task.done():
                if await request.is_disconnected():
                    cancel.set()
                    break
                await asyncio.sleep(.05)
            result = await asyncio.shield(task)
            return JSONResponse(result)
        except TimeoutError:
            return response("request_timeout", 408)
        except ExtractionError as exc:
            code = str(exc) if str(exc) in ERROR_CODES else "internal_error"
            status = 429 if code == "capacity_exceeded" else 504 if code == "processing_timeout" else 422 if code in ("invalid_document", "encrypted_document", "page_limit_exceeded", "pixel_limit_exceeded", "render_limit_exceeded", "unsupported_transform") else 503
            return response(code, status)
        except Exception:
            return response("internal_error", 500)
        finally:
            cancel.set()
            if task is not None and not task.done():
                try:
                    await asyncio.shield(task)
                except BaseException:
                    pass
            if lease is not None:
                lease.__exit__(None, None, None)

    return app
