"""Transport resilience/provenance, with deterministic local responses only."""
from unittest.mock import Mock
from concurrent.futures import ThreadPoolExecutor
from dataclasses import FrozenInstanceError

import httpx
import pytest

from agent.hermes_agent import GeminiAiAgent


def successful_response():
    return httpx.Response(200, json={"candidates": [{"finishReason": "STOP", "content": {
        "parts": [{"text": "Hãy chia ba bài tập thành ba mục tiêu nhỏ."}]
    }}]})


def test_one_transient_timeout_can_recover_without_generic_fallback():
    agent = GeminiAiAgent(api_key="test-only", vector_store=Mock(), retry_backoff=0)
    attempts = []

    def respond(request):
        attempts.append(request)
        if len(attempts) == 1:
            raise httpx.ReadTimeout("temporary transport issue", request=request)
        return successful_response()

    agent.close()
    agent._http = httpx.Client(transport=httpx.MockTransport(respond))
    try:
        reply = agent.generate_chat_response("rules", "plan", fallback_reply="generic fallback")
        assert reply == "Hãy chia ba bài tập thành ba mục tiêu nhỏ."
        assert len(attempts) == 2
    finally:
        agent.close()


def test_result_metadata_survives_other_requests_and_is_immutable():
    agent = GeminiAiAgent(api_key="test-only", vector_store=Mock(), max_retries=0)

    def respond(request):
        if b'fail-this' in request.content:
            return httpx.Response(503, json={"error": "private provider text"})
        return successful_response()

    agent.close()
    agent._http = httpx.Client(transport=httpx.MockTransport(respond))
    try:
        with ThreadPoolExecutor(max_workers=2) as pool:
            bad, good = list(pool.map(lambda text: agent.generate_chat_result("rules", text), ["fail-this", "success"]))
        assert (bad.engine, bad.fallback_reason, bad.attempts) == ("fallback", "http_503", 1)
        assert (good.engine, good.fallback_reason, good.attempts) == ("gemini", None, 1)
        assert "private provider text" not in bad.reply
        with pytest.raises(FrozenInstanceError):
            bad.engine = "gemini"
    finally:
        agent.close()


def test_retry_after_longer_than_budget_does_not_hold_request_or_retry():
    calls = []
    agent = GeminiAiAgent(api_key="test-only", vector_store=Mock(), retry_backoff=0)
    agent.close()
    agent._http = httpx.Client(transport=httpx.MockTransport(
        lambda request: calls.append(request) or httpx.Response(429, headers={"Retry-After": "60"})))
    try:
        first = agent.generate_chat_result("rules", "question")
        second = agent.generate_chat_result("rules", "question")
        assert first.fallback_reason == "http_429" and first.attempts == 1
        assert second.fallback_reason == "provider_cooldown" and second.attempts == 0
        assert len(calls) == 1
    finally:
        agent.close()


def test_cooldown_after_repeated_failures_then_recovery():
    agent = GeminiAiAgent(api_key="test-only", vector_store=Mock(), max_retries=0)
    clock = [100.0]
    agent._clock = lambda: clock[0]
    calls = []
    agent.close()
    agent._http = httpx.Client(transport=httpx.MockTransport(
        lambda request: calls.append(request) or httpx.Response(503)))
    try:
        for _ in range(3):
            assert agent.generate_chat_result("r", "q").fallback_reason == "http_503"
        assert agent.generate_chat_result("r", "q").fallback_reason == "provider_cooldown"
        assert len(calls) == 3
        clock[0] += 31
        agent._http.close()
        agent._http = httpx.Client(transport=httpx.MockTransport(lambda _: successful_response()))
        assert agent.generate_chat_result("r", "q").engine == "gemini"
    finally:
        agent.close()


def test_timeout_configuration_is_bounded_and_non_retryable_4xx_not_retried(monkeypatch):
    monkeypatch.setenv("GEMINI_REQUEST_TIMEOUT_SECONDS", "100000")
    agent = GeminiAiAgent(api_key="test-only", vector_store=Mock(), max_retries=100)
    requests = []
    agent.close()
    agent._http = httpx.Client(transport=httpx.MockTransport(
        lambda request: requests.append(request) or httpx.Response(400)))
    try:
        result = agent.generate_chat_result("r", "q")
        assert result.attempts == 1 and result.fallback_reason == "http_400"
        assert agent.max_retries == 2
        assert requests[0].extensions["timeout"]["read"] <= 30
    finally:
        agent.close()
