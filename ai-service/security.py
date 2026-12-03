"""Admission controls for the private AI API, before JSON parsing/inference."""
import asyncio
import hmac
import ipaddress
import logging
import os
import threading
from dataclasses import dataclass

from starlette.responses import JSONResponse
from starlette.types import ASGIApp, Receive, Scope, Send

logger = logging.getLogger(__name__)
PUBLIC_PATHS = frozenset({"/api/health", "/api/ready"})
MAINTENANCE_PATHS = frozenset({"/api/rag/sync", "/api/models/reload"})


@dataclass(frozen=True)
class SecuritySettings:
    service_key: str
    development: bool = False
    max_concurrent: int = 8
    max_body_bytes: int = 1024 * 1024
    body_timeout_seconds: float = 10.0
    maintenance_enabled: bool = False

    def __post_init__(self):
        if not self.development and len(self.service_key.encode("utf-8")) < 32:
            raise ValueError("AI_SERVICE_API_KEY must contain at least 32 bytes in production")
        if not 1 <= self.max_concurrent <= 128:
            raise ValueError("AI_MAX_CONCURRENT_REQUESTS must be between 1 and 128")
        if not 1024 <= self.max_body_bytes <= 4 * 1024 * 1024:
            raise ValueError("AI_MAX_BODY_BYTES must be between 1024 and 4194304")
        if not 0 < self.body_timeout_seconds <= 30:
            raise ValueError("AI_BODY_TIMEOUT_SECONDS must be greater than 0 and at most 30")

    @classmethod
    def from_environment(cls):
        return cls(
            service_key=os.getenv("AI_SERVICE_API_KEY", ""),
            development=os.getenv("AI_ENVIRONMENT", "Production").lower() == "development",
            max_concurrent=int(os.getenv("AI_MAX_CONCURRENT_REQUESTS", "8")),
            max_body_bytes=int(os.getenv("AI_MAX_BODY_BYTES", "1048576")),
            body_timeout_seconds=float(os.getenv("AI_BODY_TIMEOUT_SECONDS", "10")),
            maintenance_enabled=os.getenv("AI_ENABLE_MAINTENANCE", "false").lower() == "true",
        )


class ServiceSecurityMiddleware:
    def __init__(self, app: ASGIApp, settings: SecuritySettings):
        self.app = app
        self.settings = settings
        # Nonblocking acquisition: never build an unbounded waiting thread/task queue.
        self.slots = threading.BoundedSemaphore(settings.max_concurrent)

    async def __call__(self, scope: Scope, receive: Receive, send: Send):
        if scope["type"] != "http":
            await self.app(scope, receive, send)
            return

        async def reject(status, detail, retry=False):
            headers = {"Cache-Control": "no-store", "X-Content-Type-Options": "nosniff"}
            if retry:
                headers["Retry-After"] = "5"
            await JSONResponse({"detail": detail}, status_code=status, headers=headers)(scope, receive, send)

        path = scope.get("path", "")
        public = path in PUBLIC_PATHS and scope.get("method") in {"GET", "HEAD"}
        if not public:
            keys = [value for name, value in scope.get("headers", []) if name.lower() == b"x-service-key"]
            if self.settings.service_key:
                valid_key = len(keys) == 1 and hmac.compare_digest(
                    keys[0], self.settings.service_key.encode("utf-8")
                )
            else:
                # No proxy headers are trusted. Development without a key is local only.
                try:
                    local = ipaddress.ip_address((scope.get("client") or ("",))[0]).is_loopback
                except ValueError:
                    local = False
                valid_key = self.settings.development and local
            if not valid_key:
                await reject(401, "Service authentication required")
                return
            if path.rstrip("/") in MAINTENANCE_PATHS and not self.settings.maintenance_enabled:
                await reject(404, "Not found")
                return

        # Health stays available while inference slots are exhausted; its handlers do no IO.
        acquired = False
        if not public:
            acquired = self.slots.acquire(blocking=False)
            if not acquired:
                await reject(503, "AI service is busy; retry later", retry=True)
                return

        started = False

        async def secure_send(message):
            nonlocal started
            if message["type"] == "http.response.start":
                started = True
                message = dict(message)
                headers = [(k, v) for k, v in message.get("headers", [])
                           if k.lower() not in {b"cache-control", b"x-content-type-options"}]
                message["headers"] = headers + [(b"cache-control", b"no-store"),
                                                 (b"x-content-type-options", b"nosniff")]
            await send(message)

        try:
            lengths = [v for k, v in scope.get("headers", []) if k.lower() == b"content-length"]
            if lengths:
                try:
                    length = int(lengths[0])
                    if len(lengths) != 1 or length < 0:
                        raise ValueError()
                except ValueError:
                    await reject(400, "Invalid content length")
                    return
                if length > self.settings.max_body_bytes:
                    await reject(413, "Request body too large")
                    return

            # Count actual received bytes too: Content-Length is optional/untrusted.
            body = bytearray()
            async with asyncio.timeout(self.settings.body_timeout_seconds):
                while True:
                    message = await receive()
                    if message["type"] == "http.disconnect":
                        return
                    chunk = message.get("body", b"")
                    if len(body) + len(chunk) > self.settings.max_body_bytes:
                        await reject(413, "Request body too large")
                        return
                    body.extend(chunk)
                    if not message.get("more_body", False):
                        break
            delivered = False

            async def bounded_receive():
                nonlocal delivered
                if not delivered:
                    delivered = True
                    return {"type": "http.request", "body": bytes(body), "more_body": False}
                return await receive()

            await self.app(scope, bounded_receive, secure_send)
        except TimeoutError:
            if started:
                raise
            await reject(408, "Request body timed out")
        except Exception as exc:
            # Avoid logging prompts, student facts, credentials or upstream exception text.
            logger.error("AI request failed (%s)", type(exc).__name__)
            if started:
                raise
            await reject(500, "AI service could not process the request")
        finally:
            if acquired:
                self.slots.release()
