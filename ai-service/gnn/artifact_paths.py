"""Resolve one immutable artifact bundle; research candidates are never promoted implicitly."""
import hashlib
import json
import os
from dataclasses import dataclass
from pathlib import Path

LEGACY_ROOT = Path(__file__).resolve().parent
REQUIRED_FILES = (
    "data/processed/graph.pt", "data/processed/weekly_sequences.pt",
    "data/processed/student_features.csv", "data/processed/feature_scaling.json",
    "models/best_hgt_model.pt", "models/best_temporal_hgt.pt",
    "data/raw/provenance.json", "data/raw/studentInfo.csv",
    "data/raw/assessments.csv", "data/raw/studentAssessment.csv",
)


@dataclass(frozen=True)
class ArtifactBundle:
    root: Path
    model_validation_status: str
    temporal_enabled: bool

    @property
    def processed(self):
        return self.root / "data" / "processed"

    @property
    def models(self):
        return self.root / "models"


def write_research_manifest(root):
    """Hash the full bundle after evaluation. Promotion requires a separate review."""
    root = Path(root).resolve()
    files = {p.relative_to(root).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest()
             for folder in ("data", "models") for p in (root / folder).rglob("*") if p.is_file()}
    manifest = {
        "schema_version": 1, "causal_pipeline_version": 2, "runtime_approved": False,
        "model_validation_status": "research_only_missing_school_validation",
        "files": files,
        "feature_contract": {"student_dim": 10, "sequence_dim": 10,
                             "actual_prior_gpa_available": False, "actual_attendance_available": False},
        "reason": "OULAD lacks actual prior GPA, classroom attendance and grade publication timestamps. Held-out course evaluation does not establish school deployment validity.",
    }
    (root / "artifact_manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    return manifest


def resolve_artifacts():
    configured = os.environ.get("GNN_ARTIFACT_ROOT")
    if not configured:
        return ArtifactBundle(LEGACY_ROOT, "unvalidated_legacy", False)
    root = Path(configured).resolve()
    manifest_path = root / "artifact_manifest.json"
    if not manifest_path.is_file():
        raise ValueError("GNN_ARTIFACT_ROOT requires artifact_manifest.json; no fallback to another bundle")
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    if manifest.get("schema_version") != 1 or manifest.get("causal_pipeline_version") != 2:
        raise ValueError("Unsupported GNN artifact manifest/pipeline version")
    if manifest.get("runtime_approved") is not True:
        raise ValueError("GNN artifact bundle is research-only and has not been approved for runtime")
    contract = manifest.get("feature_contract", {})
    if not all(contract.get(key) is True for key in ("actual_prior_gpa_available", "actual_attendance_available")):
        raise ValueError("GNN artifact bundle does not support the runtime school feature contract")
    hashes = manifest.get("files", {})
    if not set(REQUIRED_FILES).issubset(hashes):
        raise ValueError("Incomplete GNN artifact manifest")
    for relative, expected in hashes.items():
        path = (root / relative).resolve()
        if root not in path.parents or not path.is_file():
            raise ValueError("Invalid or missing GNN bundle file")
        if hashlib.sha256(path.read_bytes()).hexdigest() != expected:
            raise ValueError("GNN artifact bundle hash mismatch: " + relative)
    return ArtifactBundle(root, "validated_bundle", True)


def validate_loaded_shapes(bundle, graph, frame, sequence, checkpoint, temporal_checkpoint=None):
    """Check graph order/shape and checkpoint compatibility before inference."""
    dims = {node: int(graph[node].x.shape[1]) for node in graph.node_types}
    if checkpoint["in_dims"] != dims or len(frame) != int(graph["student"].num_nodes):
        raise ValueError("Incompatible graph, feature rows or checkpoint dimensions")
    if not frame.node_idx.tolist() == list(range(len(frame))):
        raise ValueError("Student feature row order does not match graph nodes")
    if bundle.temporal_enabled:
        if int(getattr(graph, "causal_pipeline_version", 0)) != 2 or checkpoint.get("causal_pipeline_version") != 2:
            raise ValueError("GNN graph and static checkpoint have incompatible temporal provenance")
        if temporal_checkpoint is None or temporal_checkpoint.get("causal_pipeline_version") != 2:
            raise ValueError("GNN temporal checkpoint provenance is missing")
        if temporal_checkpoint["in_dims"] != dims or sequence.shape[0] != len(frame):
            raise ValueError("GNN temporal artifacts are incompatible")
        if temporal_checkpoint["seq_in_dim"] != sequence.shape[2]:
            raise ValueError("GNN sequence channels do not match temporal checkpoint")
