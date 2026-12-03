import os
import sys

# Make `gnn`, `rag`, `agent`, `main` importable when running `pytest` from ai-service/
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
if ROOT not in sys.path:
    sys.path.insert(0, ROOT)

# Explicit test credentials; never call external Gemini services from this suite.
os.environ["AI_ENVIRONMENT"] = "Production"
os.environ["AI_SERVICE_API_KEY"] = "local-security-test-key-not-for-deployment"
os.environ["GEMINI_API_KEY"] = ""
