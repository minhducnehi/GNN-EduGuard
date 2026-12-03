"""Validate and train an isolated warning candidate from timestamped school observations.

No mappings are inferred from UCI/OULAD fields. See REAL_SCHOOL_DATA_CONTRACT.md.
"""
import argparse
import hashlib
import json
from pathlib import Path

import numpy as np
import pandas as pd
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import brier_score_loss, confusion_matrix, f1_score, roc_auc_score
from sklearn.preprocessing import StandardScaler

from gnn.train_warning_outcomes import FEATURES

TARGETS = ["y_nghi_hoc", "y_truot_mon"]
TIMES = ["observed_at", "feature_available_at", "outcome_available_at"]
REQUIRED = ["student_id", "cohort", "split", *TIMES, *FEATURES, *TARGETS]


def validate_school_data(frame, provenance):
    missing = sorted(set(REQUIRED) - set(frame.columns))
    if missing:
        raise ValueError("Missing required school data columns: " + ", ".join(missing))
    if provenance.get("source_kind") != "real_school_observations" or not provenance.get("source_name"):
        raise ValueError("Explicit real-school source provenance is required")
    if not set(FEATURES + TARGETS).issubset(provenance.get("definitions", {})):
        raise ValueError("Define each feature and outcome explicitly in provenance; no inferred mappings")
    frame = frame.copy()
    if frame[REQUIRED].isna().any().any() or frame.student_id.duplicated().any():
        raise ValueError("Require complete records and one independent snapshot per student")
    for key in TIMES:
        frame[key] = pd.to_datetime(frame[key], utc=True, errors="raise")
    if (frame.feature_available_at > frame.observed_at).any():
        raise ValueError("Features cannot become available after their prediction snapshot")
    if (frame.outcome_available_at <= frame.observed_at).any():
        raise ValueError("Outcomes must be recorded strictly after the prediction snapshot")
    if set(frame.split) != {"train", "validation", "test"}:
        raise ValueError("Explicit train/validation/test split required")
    if (frame.groupby("cohort").split.nunique() != 1).any():
        raise ValueError("A cohort must belong to exactly one split")
    for earlier, later in [("train", "validation"), ("validation", "test")]:
        if frame.loc[frame.split.eq(earlier), "outcome_available_at"].max() >= frame.loc[frame.split.eq(later), "observed_at"].min():
            raise ValueError("Chronological holdout requires earlier outcomes before later prediction snapshots")
    for key, low, high in [(FEATURES[0], 0, 1), (FEATURES[1], 0, 10), (FEATURES[2], 0, 4), (FEATURES[3], 0, 4)]:
        frame[key] = pd.to_numeric(frame[key], errors="raise")
        if not frame[key].between(low, high).all():
            raise ValueError(f"{key} must be finite and in [{low}, {high}]")
    for target in TARGETS:
        if not frame[target].isin([0, 1]).all():
            raise ValueError("Targets must be observed binary outcomes, not risk labels")
        for part in ("train", "validation", "test"):
            if frame.loc[frame.split.eq(part), target].nunique() != 2:
                raise ValueError(f"{target} needs both classes in {part}")
    return frame


def train_candidate(frame):
    models = {}
    train, val, test = [frame.split.eq(s) for s in ("train", "validation", "test")]
    x = frame[FEATURES]
    scaler = StandardScaler().fit(x[train])
    for target in TARGETS:
        y = frame[target].astype(int)
        model = LogisticRegression(max_iter=1000, random_state=42).fit(scaler.transform(x[train]), y[train])
        val_scores = model.predict_proba(scaler.transform(x[val]))[:, 1]
        thresholds = np.linspace(0.05, 0.95, 91)
        threshold = float(max(thresholds, key=lambda t: f1_score(y[val], val_scores >= t, average="macro")))
        weights = model.coef_[0] / scaler.scale_
        intercept = float(model.intercept_[0] - weights @ scaler.mean_)
        scores = model.predict_proba(scaler.transform(x[test]))[:, 1]
        np.testing.assert_allclose(scores, 1 / (1 + np.exp(-(x[test] @ weights + intercept))))
        models[target] = {"intercept": intercept, **dict(zip(FEATURES, map(float, weights))),
                          "threshold": threshold, "center": dict(zip(FEATURES, map(float, scaler.mean_))),
                          "testAuc": float(roc_auc_score(y[test], scores)),
                          "testBrier": float(brier_score_loss(y[test], scores)),
                          "testMacroF1": float(f1_score(y[test], scores >= threshold, average="macro")),
                          "testConfusion": dict(zip(("tn", "fp", "fn", "tp"), map(int, confusion_matrix(y[test], scores >= threshold).ravel())))}
    return models


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--csv", type=Path, required=True)
    parser.add_argument("--provenance", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--validate-only", action="store_true")
    args = parser.parse_args()
    root, served = args.output.resolve(), Path(__file__).resolve().parent
    if root == served or served in root.parents or (root.exists() and any(root.iterdir())):
        parser.error("Use a new empty directory outside served gnn/ artifacts")
    provenance = json.loads(args.provenance.read_text(encoding="utf-8"))
    frame = validate_school_data(pd.read_csv(args.csv), provenance)
    report = {"runtime_approved": False, "source_sha256": hashlib.sha256(args.csv.read_bytes()).hexdigest(),
              "provenance": provenance, "split_counts": frame.split.value_counts().to_dict(),
              "split_strategy": "chronological_cohort_holdout_with_disjoint_students",
              "limitations": ["Requires independent validation across schools and cohorts before promotion",
                              "Brier score is diagnostic; probabilities are not certified calibrated"]}
    root.mkdir(parents=True, exist_ok=True)
    if not args.validate_only:
        (root / "warning_outcomes.json").write_text(json.dumps(train_candidate(frame), indent=2, allow_nan=False) + "\n", encoding="utf-8")
    (root / "validation_report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(f"School data contract passed for {len(frame)} records; research output at {root}; not promoted")


if __name__ == "__main__":
    main()
