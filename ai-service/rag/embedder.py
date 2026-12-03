import math
import os
import threading
import time
from typing import List, Optional

import httpx

EMBEDDING_MODEL = "gemini-embedding-001"
EMBEDDING_DIM = 768
GEMINI_BASE_URL = "https://generativelanguage.googleapis.com/v1beta"
TRANSIENT_HTTP_STATUSES = {429, 503}


class EmbeddingUnavailable(RuntimeError):
    """Safe diagnostic that never includes API credentials or document contents."""


class GeminiEmbedder:
    def __init__(
        self,
        model: Optional[str] = None,
        api_key: Optional[str] = None,
        *,
        max_retries: int = 2,
        retry_backoff: float = 0.8,
    ):
        self.model = (model or os.getenv("GEMINI_EMBEDDING_MODEL") or EMBEDDING_MODEL).strip().removeprefix("models/")
        self.api_key = (api_key if api_key is not None else os.getenv("GEMINI_API_KEY", "")).strip()
        self.max_retries = max(0, max_retries)
        self.retry_backoff = max(0.0, retry_backoff)
        self._client = httpx.Client(timeout=20.0)
        self._cache: dict[tuple[str, str], List[float]] = {}
        self._cache_lock = threading.Lock()

    @property
    def configured(self) -> bool:
        return bool(self.api_key)

    def close(self) -> None:
        self._client.close()

    def get_embedding(self, text: str, *, task_type: str = "SEMANTIC_SIMILARITY") -> List[float]:
        """Return a normalized Gemini vector; never substitute a different vector space."""
        if not self.configured:
            raise EmbeddingUnavailable("GEMINI_API_KEY is not configured")
        cache_key = (task_type, text)
        with self._cache_lock:
            cached = self._cache.get(cache_key)
        if cached is not None:
            return cached

        try:
            response = None
            for attempt in range(self.max_retries + 1):
                response = self._client.post(
                    f"{GEMINI_BASE_URL}/models/{self.model}:embedContent",
                    headers={"x-goog-api-key": self.api_key},
                    json={
                        "model": f"models/{self.model}",
                        "content": {"parts": [{"text": text}]},
                        # The deployed embedding-001 endpoint honors these top-level
                        # fields; nested embedContentConfig can silently return 3072 dims.
                        "taskType": task_type,
                        "outputDimensionality": EMBEDDING_DIM,
                    },
                )
                if response.status_code not in TRANSIENT_HTTP_STATUSES or attempt >= self.max_retries:
                    break
                if self.retry_backoff > 0:
                    time.sleep(self.retry_backoff * (2 ** attempt))
            response.raise_for_status()
            values = response.json()["embedding"]["values"]
            if len(values) != EMBEDDING_DIM:
                raise ValueError("Unexpected embedding dimension")
            vector = [float(value) for value in values]
            if not all(math.isfinite(value) for value in vector):
                raise ValueError("Non-finite embedding")
            norm = math.sqrt(sum(value * value for value in vector))
            if not norm:
                raise ValueError("Empty embedding")
            vector = [value / norm for value in vector]
        except httpx.HTTPStatusError as exc:
            raise EmbeddingUnavailable(f"Gemini embedding HTTP {exc.response.status_code}") from None
        except (httpx.HTTPError, ValueError, KeyError, TypeError) as exc:
            raise EmbeddingUnavailable(f"Gemini embedding unavailable ({type(exc).__name__})") from None

        with self._cache_lock:
            if len(self._cache) >= 512:
                self._cache.pop(next(iter(self._cache)))
            self._cache[cache_key] = vector
        return vector

    def get_embeddings_batch(self, texts: List[str]) -> List[List[float]]:
        return [self.get_embedding(text) for text in texts]

    @staticmethod
    def cosine_similarity(vec_a: List[float], vec_b: List[float]) -> float:
        dot = sum(a * b for a, b in zip(vec_a, vec_b))
        norm_a = math.sqrt(sum(a * a for a in vec_a)) or 1.0
        norm_b = math.sqrt(sum(b * b for b in vec_b)) or 1.0
        return max(0.0, min(1.0, dot / (norm_a * norm_b)))
