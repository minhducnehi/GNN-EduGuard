import os
import hashlib
import logging
import threading
import chromadb
from typing import List, Dict, Any, Optional
from .embedder import GeminiEmbedder, EmbeddingUnavailable, EMBEDDING_DIM

CHROMA_PERSIST_DIR = os.path.join(os.path.dirname(__file__), "..", "data", "chroma_db")
logger = logging.getLogger(__name__)
INDEX_SCHEMA_VERSION = 2


def classify_source(source: str) -> str:
    """Categories describe document purpose, never institutional approval."""
    folder = source.replace("\\", "/").split("/", 1)[0]
    return {"mon-hoc": "teaching", "quy-che": "policy",
            "huong-dan-can-thiep": "advising"}.get(folder, "reference")

class ObsidianVectorStore:
    def __init__(self, persist_dir: str = CHROMA_PERSIST_DIR, embedder: Optional[GeminiEmbedder] = None):
        os.makedirs(persist_dir, exist_ok=True)
        self.client = chromadb.PersistentClient(path=persist_dir)
        self.embedder = embedder or GeminiEmbedder()
        # Serialize source refreshes, but do not hold the query lock during network IO.
        self.source_sync_lock = threading.RLock()
        self._index_lock = threading.RLock()
        # Separate every embedding space, including from the previous Ollama/hash index.
        fingerprint = hashlib.sha256(f"{self.embedder.model}:{EMBEDDING_DIM}:retrieval-v1".encode()).hexdigest()[:16]
        self.collection_name = f"obsidian_gemini_{fingerprint}"
        self.collection = self.client.get_or_create_collection(
            name=self.collection_name,
            metadata={"description": "Obsidian Vault Knowledge Base for Student Risk Intervention",
                      "embedding_model": self.embedder.model, "embedding_dim": EMBEDDING_DIM,
                      "hnsw:space": "cosine", "initial_sync_complete": False}
        )

    @property
    def needs_initial_sync(self) -> bool:
        metadata = self.collection.metadata or {}
        return not metadata.get("initial_sync_complete", False) or metadata.get("index_schema_version") != INDEX_SCHEMA_VERSION

    def mark_initial_sync_complete(self) -> None:
        # Chroma rejects hnsw:space in modify even when its value is unchanged.
        metadata = {key: value for key, value in (self.collection.metadata or {}).items()
                    if key != "hnsw:space"}
        self.collection.modify(metadata={**metadata, "initial_sync_complete": True,
                                         "index_schema_version": INDEX_SCHEMA_VERSION})

    def close(self) -> None:
        self.embedder.close()

    def add_document_chunk(self, doc_id: str, text: str, metadata: Dict[str, Any]):
        """Add or update a single text chunk with embedding."""
        # Resume interrupted initial indexing without paying to embed successful chunks again.
        metadata = {**metadata, "source_type": classify_source(metadata.get("source", ""))}
        existing = self.collection.get(ids=[doc_id], include=["documents", "metadatas"])
        if existing.get("documents") == [text] and existing.get("metadatas") == [metadata]:
            return
        embedding = self.embedder.get_embedding(text, task_type="RETRIEVAL_DOCUMENT")
        self.collection.upsert(
            ids=[doc_id],
            embeddings=[embedding],
            documents=[text],
            metadatas=[metadata]
        )

    def replace_source(self, source: str, chunks: List[str], metadata: Dict[str, Any], *, stop_event=None) -> bool:
        """Prepare all vectors before publishing a source; failed embeddings keep old data.

        Query readers in this process cannot see the upsert/prune intermediate state.
        Storage failures are surfaced for retry; there is no claim of a cross-process
        transaction. The deployed AI service intentionally uses one worker.
        """
        with self.source_sync_lock:
            existing = self.collection.get(where={"source": source}, include=["documents", "metadatas", "embeddings"])
            old_ids = existing.get("ids", [])
            old = {doc_id: index for index, doc_id in enumerate(old_ids)}
            ids, vectors, metadatas = [], [], []
            for index, chunk in enumerate(chunks):
                if stop_event is not None and stop_event.is_set():
                    return False
                doc_id = f"{source}#chunk_{index}"
                previous = old.get(doc_id)
                if previous is not None and existing["documents"][previous] == chunk:
                    vector = list(existing["embeddings"][previous])
                else:
                    vector = self.embedder.get_embedding(chunk, task_type="RETRIEVAL_DOCUMENT")
                ids.append(doc_id)
                vectors.append(vector)
                metadatas.append({**metadata, "source": source, "source_type": classify_source(source), "chunk_index": index})
            if stop_event is not None and stop_event.is_set():
                return False
            # Do not remove the previous source until every replacement embedding exists.
            with self._index_lock:
                if ids:
                    self.collection.upsert(ids=ids, embeddings=vectors, documents=chunks, metadatas=metadatas)
                stale = sorted(set(old_ids) - set(ids))
                if stale:
                    self.collection.delete(ids=stale)
            return True

    def delete_source(self, source: str) -> None:
        with self.source_sync_lock, self._index_lock:
            self.collection.delete(where={"source": source})

    def indexed_sources(self) -> set[str]:
        with self._index_lock:
            records = self.collection.get(include=["metadatas"])
        return {m["source"] for m in records.get("metadatas", []) if m and m.get("source")}

    def search(self, query: str, n_results: int = 2, *, category: Optional[str] = None) -> List[Dict[str, Any]]:
        """Search similar document chunks by query text."""
        if category is not None and category not in {"teaching", "policy", "advising", "reference"}:
            raise ValueError("Unknown knowledge category")
        count = self.collection.count()
        if not count or not self.embedder.configured or n_results <= 0:
            return []
        n_results = min(n_results, 2)
        try:
            query_embedding = self.embedder.get_embedding(query, task_type="RETRIEVAL_QUERY")
        except EmbeddingUnavailable as exc:
            logger.warning("RAG search skipped: %s", exc)
            return []
        with self._index_lock:
            where = {"source_type": category} if category else {
                "source_type": {"$in": ["teaching", "policy", "advising"]}}
            eligible = self.collection.get(where=where, include=["metadatas"])
            eligible_count = len(eligible.get("ids", []))
            if not eligible_count and category is not None:
                return []
            # Old indexes remain readable until metadata migration; generic reference
            # searches can explicitly request category='reference'.
            kwargs = {"where": where} if eligible_count else {}
            results = self.collection.query(
                query_embeddings=[query_embedding],
                n_results=min(n_results, eligible_count or count),
                **kwargs,
            )

        formatted = []
        if results and "documents" in results and results["documents"]:
            docs = results["documents"][0]
            metas = results["metadatas"][0] if "metadatas" in results else [{}] * len(docs)
            distances = results["distances"][0] if "distances" in results else [0.0] * len(docs)
            for doc, meta, dist in zip(docs, metas, distances):
                formatted.append({
                    "content": doc,
                    "metadata": meta,
                    "distance": dist
                })
        return formatted

    def get_stats(self) -> Dict[str, Any]:
        """Return total chunks count in collection."""
        return {
            "collection_name": self.collection_name,
            "total_chunks": self.collection.count(),
            "embedding_model": self.embedder.model,
            "embedding_configured": self.embedder.configured,
            "initial_sync_complete": not self.needs_initial_sync,
        }
