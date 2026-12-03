# Build from the repository root: docker build -f ai-service/Dockerfile .
FROM python:3.12-slim-bookworm

ENV PYTHONDONTWRITEBYTECODE=1 \
    PYTHONUNBUFFERED=1 \
    PYTHONIOENCODING=utf-8 \
    PIP_DISABLE_PIP_VERSION_CHECK=1

WORKDIR /app/ai-service

RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates libgomp1 \
    && rm -rf /var/lib/apt/lists/* \
    && useradd --uid 10001 --create-home --shell /usr/sbin/nologin app

COPY ai-service/requirements.txt ai-service/requirements-docker.txt ./
# The CPU wheel avoids downloading CUDA libraries for this CPU inference service.
RUN python -m pip install --no-cache-dir torch==2.15.0 --index-url https://download.pytorch.org/whl/cpu \
    && python -m pip install --no-cache-dir -r requirements-docker.txt \
    && python -m pip check

COPY --chown=10001:10001 ai-service/main.py ai-service/security.py ./
COPY --chown=10001:10001 ai-service/agent/ ./agent/
COPY --chown=10001:10001 ai-service/rag/ ./rag/
COPY --chown=10001:10001 ai-service/gnn/*.py ./gnn/
COPY --chown=10001:10001 ai-service/gnn/models/ ./gnn/models/
COPY --chown=10001:10001 ai-service/gnn/data/processed/ ./gnn/data/processed/
# These raw tables supply assignment issue context at inference time.
COPY --chown=10001:10001 ai-service/gnn/data/raw/studentInfo.csv \
    ai-service/gnn/data/raw/assessments.csv \
    ai-service/gnn/data/raw/studentAssessment.csv \
    ai-service/gnn/data/raw/studentRegistration.csv ./gnn/data/raw/
COPY --chown=10001:10001 knowledge-vault/ /app/knowledge-vault/

# ChromaDB starts fresh in Docker; Compose persists this directory in a volume.
RUN mkdir -p /app/ai-service/data/chroma_db \
    && chown -R 10001:10001 /app/ai-service/data \
    && test -s gnn/models/best_hgt_model.pt \
    && test -s gnn/models/best_temporal_hgt.pt \
    && test -s gnn/data/processed/graph.pt \
    && test -s gnn/data/processed/weekly_sequences.pt \
    && test -s gnn/data/processed/student_features.csv

USER 10001:10001
EXPOSE 8000
HEALTHCHECK --interval=30s --timeout=10s --start-period=120s --retries=3 \
    CMD python -c "import urllib.request; urllib.request.urlopen('http://127.0.0.1:8000/api/ready', timeout=5)" || exit 1

# One worker owns the mutable live GNN state and the vault watcher.
CMD ["python", "-m", "uvicorn", "main:app", "--host", "0.0.0.0", "--port", "8000", "--workers", "1", "--limit-concurrency", "32", "--timeout-keep-alive", "5", "--no-proxy-headers"]
