import json
import math
import threading

import httpx
import pytest

from rag.embedder import EMBEDDING_DIM, EmbeddingUnavailable, GeminiEmbedder
from rag.vector_store import ObsidianVectorStore
from rag.obsidian_watcher import ObsidianVaultSync


def make_embedder(handler, *, model="gemini-embedding-001", api_key="test-key", max_retries=0, retry_backoff=0.0):
    embedder = GeminiEmbedder(model=model, api_key=api_key, max_retries=max_retries, retry_backoff=retry_backoff)
    embedder._client.close()
    embedder._client = httpx.Client(transport=httpx.MockTransport(handler))
    return embedder


def embedding_response(request):
    # Match the live embedding-001 behavior: only the top-level field reduces
    # dimensions; a nested embedContentConfig is silently ignored.
    dimensions = json.loads(request.content).get("outputDimensionality", 3072)
    return httpx.Response(200, json={"embedding": {"values": [2.0] * dimensions}})


def test_gemini_embeddings_auth_tasks_normalization_and_cache():
    requests = []

    def handler(request):
        requests.append(request)
        return embedding_response(request)

    embedder = make_embedder(handler)
    try:
        vector = embedder.get_embedding("Quy chế học tập", task_type="RETRIEVAL_DOCUMENT")
        assert math.isclose(sum(value * value for value in vector), 1.0)
        assert embedder.get_embedding("Quy chế học tập", task_type="RETRIEVAL_DOCUMENT") == vector
        embedder.get_embedding("Quy chế học tập", task_type="RETRIEVAL_QUERY")
        assert len(requests) == 2
        assert str(requests[0].url) == (
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-embedding-001:embedContent"
        )
        assert requests[0].headers["x-goog-api-key"] == "test-key"
        assert "test-key" not in str(requests[0].url)
        assert json.loads(requests[0].content) == {
            "model": "models/gemini-embedding-001",
            "content": {"parts": [{"text": "Quy chế học tập"}]},
            "taskType": "RETRIEVAL_DOCUMENT",
            "outputDimensionality": 768,
        }
        assert json.loads(requests[1].content)["taskType"] == "RETRIEVAL_QUERY"
    finally:
        embedder.close()


def test_missing_key_never_calls_network():
    embedder = make_embedder(lambda request: pytest.fail("Network must not be called"), api_key="")
    try:
        with pytest.raises(EmbeddingUnavailable, match="GEMINI_API_KEY"):
            embedder.get_embedding("anything")
    finally:
        embedder.close()


@pytest.mark.parametrize("body", [
    {"embedding": {"values": [1.0]}},
    {"embedding": {"values": [0.0] * EMBEDDING_DIM}},
    {},
])
def test_invalid_vectors_are_rejected_without_hash_fallback(body):
    embedder = make_embedder(lambda request: httpx.Response(200, json=body))
    try:
        with pytest.raises(EmbeddingUnavailable):
            embedder.get_embedding("anything")
    finally:
        embedder.close()


def test_failed_request_is_sanitized_and_can_recover():
    requests = []

    def handler(request):
        requests.append(request)
        if len(requests) == 1:
            return httpx.Response(429, json={"error": "secret test-key document text"})
        return embedding_response(request)

    embedder = make_embedder(handler)
    try:
        with pytest.raises(EmbeddingUnavailable, match="HTTP 429") as error:
            embedder.get_embedding("document text")
        assert "test-key" not in str(error.value)
        assert "document text" not in str(error.value)
        assert len(embedder.get_embedding("document text")) == EMBEDDING_DIM
        assert len(requests) == 2
    finally:
        embedder.close()


def test_new_collection_isolated_from_legacy_and_other_model(tmp_path):
    embedder = make_embedder(embedding_response)
    store = ObsidianVectorStore(str(tmp_path / "db"), embedder=embedder)
    other_embedder = make_embedder(embedding_response, model="another-embedding-model")
    other = ObsidianVectorStore(str(tmp_path / "db"), embedder=other_embedder)
    try:
        old = store.client.get_or_create_collection("obsidian_knowledge")
        old.upsert(ids=["old"], documents=["legacy"], embeddings=[[1.0] * EMBEDDING_DIM])
        assert store.collection_name != other.collection_name
        assert store.collection.count() == 0
        store.add_document_chunk("one", "Quy chế chuyên cần", {"source": "test.md"})
        assert store.search("Quy chế")[0]["content"] == "Quy chế chuyên cần"
        assert old.count() == 1
        assert other.collection.count() == 0
        store.mark_initial_sync_complete()
        assert not store.needs_initial_sync
        reopened = ObsidianVectorStore(str(tmp_path / "db"), embedder=embedder)
        assert not reopened.needs_initial_sync
    finally:
        store.close()
        other.close()


def test_index_resume_and_failure_do_not_modify_vault(tmp_path):
    requests = []
    unavailable = [True]

    def handler(request):
        requests.append(request)
        if unavailable[0]:
            return httpx.Response(503)
        return embedding_response(request)

    vault = tmp_path / "vault"
    vault.mkdir()
    texts = {f"{i}.md": (f"# Quy chế {i}\n\n" + "Chuyên cần và bài tập học phần. " * 3) for i in range(3)}
    for name, text in texts.items():
        (vault / name).write_text(text, encoding="utf-8")
    embedder = make_embedder(handler)
    store = ObsidianVectorStore(str(tmp_path / "db"), embedder=embedder)
    syncer = ObsidianVaultSync(str(vault), store=store)
    try:
        assert not syncer.sync_all(update_links=False)["sync_complete"]
        assert store.needs_initial_sync
        assert len(requests) == 1  # Stop immediately on outage instead of timing out per file.
        assert store.collection.count() == 0
        unavailable[0] = False
        assert syncer.sync_all(update_links=False)["sync_complete"]
        assert not store.needs_initial_sync
        count = len(requests)
        embedder._cache.clear()
        syncer.sync_all(update_links=False)
        assert len(requests) == count  # Completed chunks are reused across process cache misses.
        assert all((vault / name).read_text(encoding="utf-8") == text for name, text in texts.items())
        unavailable[0] = True
        assert store.search("a new query") == []
    finally:
        store.close()


def test_unconfigured_store_starts_without_network_or_indexing(tmp_path):
    embedder = make_embedder(lambda request: pytest.fail("Network must not be called"), api_key="")
    store = ObsidianVectorStore(str(tmp_path / "db"), embedder=embedder)
    try:
        vault = tmp_path / "vault"
        vault.mkdir()
        (vault / "test.md").write_text("Một quy chế cần được lập chỉ mục để tra cứu tài liệu.", encoding="utf-8")
        stats = ObsidianVaultSync(str(vault), store=store).sync_all(update_links=False)
        assert not stats["sync_complete"]
        assert stats["total_chunks"] == 0
        assert store.search("test") == []
    finally:
        store.close()


@pytest.mark.parametrize("transient_status", [429, 503])
def test_transient_embedding_status_retries_when_enabled(transient_status):
    requests = []

    def handler(request):
        requests.append(request)
        if len(requests) < 2:
            return httpx.Response(transient_status, json={"error": "rate limit"})
        return embedding_response(request)

    embedder = make_embedder(handler, max_retries=2, retry_backoff=0.0)
    try:
        vector = embedder.get_embedding("Quy chế chuyên cần")
        assert len(vector) == EMBEDDING_DIM
        assert len(requests) == 2
    finally:
        embedder.close()


def test_shutdown_stops_indexing_between_chunks(tmp_path):
    stopped = threading.Event()
    requests = []

    def handler(request):
        requests.append(request)
        stopped.set()
        return embedding_response(request)

    embedder = make_embedder(handler)
    store = ObsidianVectorStore(str(tmp_path / "db"), embedder=embedder)
    try:
        vault = tmp_path / "vault"
        vault.mkdir()
        (vault / "test.md").write_text("Quy chế. " * 60 + "\n\n" + "Chuyên cần. " * 60, encoding="utf-8")
        stats = ObsidianVaultSync(str(vault), store=store).sync_all(update_links=False, stop_event=stopped)
        assert not stats["sync_complete"]
        assert stats["total_chunks"] == 0  # A stopped source refresh never publishes a partial document.
        assert len(requests) == 1
    finally:
        store.close()
