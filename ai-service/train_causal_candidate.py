"""Train isolated causal candidates; never replace served artifacts automatically."""
import argparse
import hashlib
import json
import time
from pathlib import Path

import torch


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--students", type=int, default=3000)
    parser.add_argument("--epochs", type=int, default=60)
    parser.add_argument("--temporal-epochs", type=int, default=40)
    parser.add_argument("--split", choices=["stratified", "course_holdout"], default="course_holdout")
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    root = args.output.resolve()
    served = Path(__file__).resolve().parent / "gnn"
    if root == served or served in root.parents or (root.exists() and any(root.iterdir())):
        parser.error("Use a new empty candidate directory outside the served gnn/ tree")
    root.mkdir(parents=True, exist_ok=True)
    torch.set_num_threads(4)
    from gnn.prepare_oulad_scale import extract_oulad_3000
    from gnn.train import train_hgt_model
    from gnn.temporal_model import train_and_evaluate_temporal
    from evaluate_recognition import main as evaluate
    from gnn.artifact_paths import write_research_manifest

    protected = [served / "models" / n for n in ("best_hgt_model.pt", "best_temporal_hgt.pt", "warning_outcomes.json")]
    hashes = {str(p): hashlib.sha256(p.read_bytes()).hexdigest() for p in protected if p.exists()}
    started = time.perf_counter()
    raw, processed, models = root / "data" / "raw", root / "data" / "processed", root / "models"
    kwargs = {"out_dir": str(raw), "target_students": args.students}
    if args.archive: kwargs["zip_path"] = str(args.archive)
    extraction = extract_oulad_3000(**kwargs)
    static = train_hgt_model(epochs=args.epochs, raw_dir=str(raw), processed_dir=str(processed), models_dir=str(models),
                             split_strategy=args.split, run_baseline_models=False, feature_importance=False)
    temporal = train_and_evaluate_temporal(epochs=args.temporal_epochs, raw_dir=str(raw), processed_dir=str(processed), models_dir=str(models))
    evaluate(["--artifact-root", str(root), "--output", str(root / "recognition_evaluation.json")])
    unchanged = all(hashlib.sha256(Path(p).read_bytes()).hexdigest() == h for p, h in hashes.items())
    report = {
        "promoted": False, "served_checkpoints_unchanged": unchanged,
        "elapsed_seconds": round(time.perf_counter() - started, 2), "split": args.split,
        "epochs": {"static": args.epochs, "temporal": args.temporal_epochs},
        "extraction": extraction, "static": static, "temporal": temporal,
        "limitations": ["Missing actual prior GPA and classroom attendance in OULAD", "Missing score publication times; no grades in early snapshots", "Course holdout is not a new-school or chronological validation", "No school outcome data supplied; synthetic dropout classifier not retrained", "GNN is transductive: heldout graph features available, heldout labels excluded", "No automatic promotion; old and new split/data features differ"],
    }
    (root / "candidate_report.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    write_research_manifest(root)
    if not unchanged: raise RuntimeError("A served checkpoint changed during candidate training; investigate concurrent work")
    print(f"Candidate completed in {report['elapsed_seconds']}s at {root}; not promoted.", flush=True)


if __name__ == "__main__":
    main()
