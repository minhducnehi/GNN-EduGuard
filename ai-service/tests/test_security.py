"""Security controls tested without loading GNN models or calling providers."""
import asyncio

import httpx
import pytest
from fastapi import FastAPI, Request
from fastapi.testclient import TestClient

from security import SecuritySettings, ServiceSecurityMiddleware

KEY = "test-service-secret-that-is-at-least-32-bytes"
AUTH = {"X-Service-Key": KEY}


def make_app(**overrides):
    app = FastAPI()
    app.add_middleware(ServiceSecurityMiddleware, settings=SecuritySettings(service_key=KEY, **overrides))

    @app.get("/api/health")
    async def health():
        return {"status": "online"}

    @app.get("/private")
    async def private():
        return {"ok": True}

    @app.post("/body")
    async def body(request: Request):
        return {"bytes": len(await request.body())}

    @app.get("/broken")
    async def broken():
        raise RuntimeError("secret-student-record-provider-key")

    @app.post("/api/models/reload")
    async def reload_models():
        return {"mutated": True}

    return app


def test_production_fails_closed_without_strong_secret(monkeypatch):
    monkeypatch.delenv("AI_ENVIRONMENT", raising=False)
    monkeypatch.delenv("AI_SERVICE_API_KEY", raising=False)
    with pytest.raises(ValueError, match="AI_SERVICE_API_KEY"):
        SecuritySettings.from_environment()
    with pytest.raises(ValueError):
        SecuritySettings(service_key="short")


def test_only_health_is_public_and_duplicate_or_forged_keys_are_rejected():
    with TestClient(make_app()) as client:
        assert client.get("/api/health").status_code == 200
        assert client.get("/private").status_code == 401
        assert client.get("/private", headers={"X-Service-Key": "bad"}).status_code == 401
        assert client.get("/private", headers=[("X-Service-Key", KEY), ("X-Service-Key", KEY)]).status_code == 401
        assert client.post("/api/health").status_code == 401
        response = client.get("/private", headers=AUTH)
        assert response.status_code == 200
        assert response.headers["cache-control"] == "no-store"


def test_development_without_key_only_allows_loopback_and_ignores_forwarded_headers():
    app = ServiceSecurityMiddleware(make_app(), SecuritySettings(service_key="", development=True))
    # TestClient's synthetic peer is not a loopback address.
    with TestClient(app) as client:
        assert client.get("/private", headers={"X-Forwarded-For": "127.0.0.1"}).status_code == 401


def test_disabled_maintenance_cannot_mutate_and_errors_hide_secrets():
    with TestClient(make_app()) as client:
        assert client.post("/api/models/reload", headers=AUTH).status_code == 404
        assert client.post("/api/models/reload/", headers=AUTH).status_code == 404
        response = client.get("/broken", headers=AUTH)
        assert response.status_code == 500
        assert "secret" not in response.text
        # The failed request must release its concurrency slot.
        assert client.get("/private", headers=AUTH).status_code == 200


def test_oversized_content_length_and_chunked_body_are_rejected():
    with TestClient(make_app(max_body_bytes=1024)) as client:
        assert client.post("/body", headers=AUTH, content=b"x" * 1025).status_code == 413
        assert client.post("/body", headers=AUTH, content=iter([b"a" * 600, b"b" * 600])).status_code == 413
        assert client.post("/body", headers=AUTH, content=b"x" * 1024).json() == {"bytes": 1024}


def test_overload_rejects_immediately_health_stays_live_and_slots_recover():
    async def run():
        app = make_app(max_concurrent=1)
        entered, release = asyncio.Event(), asyncio.Event()

        @app.get("/slow")
        async def slow():
            entered.set()
            await release.wait()
            return {"ok": True}

        async with httpx.AsyncClient(transport=httpx.ASGITransport(app=app), base_url="http://ai") as client:
            first = asyncio.create_task(client.get("/slow", headers=AUTH))
            try:
                await asyncio.wait_for(entered.wait(), timeout=2)
                second = await client.get("/private", headers=AUTH)
                assert second.status_code == 503
                assert second.headers["Retry-After"] == "5"
                assert (await client.get("/api/health")).status_code == 200
            finally:
                release.set()
                assert (await first).status_code == 200
            assert (await client.get("/private", headers=AUTH)).status_code == 200

    asyncio.run(run())


def test_slow_body_timeout_releases_slot():
    async def run():
        app = ServiceSecurityMiddleware(make_app(), SecuritySettings(
            service_key=KEY, max_concurrent=1, body_timeout_seconds=0.01))
        messages = []

        async def receive():
            await asyncio.sleep(1)
            return {"type": "http.request", "body": b"", "more_body": False}

        async def send(message):
            messages.append(message)

        await app({"type": "http", "path": "/body", "method": "POST",
                   "headers": [(b"x-service-key", KEY.encode())]}, receive, send)
        assert messages[0]["status"] == 408
        assert app.slots.acquire(blocking=False)
        app.slots.release()

    asyncio.run(run())
