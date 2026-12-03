"""Fit the two alert outcomes (dropout & course failure) using effective attendance (late = -0.5),
exam/LMS grade (missed = 0), cumulative GPA across all prior semesters, and latest-semester GPA."""
import argparse
import json
from pathlib import Path
from zipfile import ZipFile

import numpy as np
import pandas as pd
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import confusion_matrix, roc_auc_score, roc_curve
from sklearn.preprocessing import StandardScaler


MODEL = Path(__file__).parent / "models" / "warning_outcomes.json"
FEATURES = ["absenceRate", "assignmentGrade", "cumulativeGpa", "latestGpa"]


def train(archive_path):
    with ZipFile(archive_path) as archive:
        def read_table(name):
            path = next(n for n in archive.namelist() if n.endswith(f"/{name}.csv"))
            with archive.open(path) as source:
                table = pd.read_csv(source).set_index("ma_mau")
                if not table.index.is_unique:
                    raise ValueError(f"Duplicate sample identifier in {name}")
                return table

        raw = read_table("X_features")
        labels = read_table("NhanKetQua").loc[raw.index]
        split = read_table("ChiaTap").loc[raw.index, "tap"]

    # Effective absence rate: full absence periods + late arrivals (-0.5 session = 2.5 periods out of 5-period session)
    held_periods = raw.tiet_da_to_chuc.where(raw.tiet_da_to_chuc > 0)
    late_periods = 2.5 * raw.lan_di_muon.fillna(0.0) if "lan_di_muon" in raw.columns else 0.0
    effective_missed = (raw.tiet_vang + late_periods).clip(lower=0.0)
    absence_rate = (effective_missed / held_periods).clip(upper=1.0)

    # Combine homework/LMS & midterm process score when available (missing = 0)
    if "diem_giua_ky" in raw.columns:
        proc_grade = 0.5 * raw.diem_bai_tap.fillna(0.0) + 0.5 * raw.diem_giua_ky.fillna(0.0)
    else:
        proc_grade = raw.diem_bai_tap.fillna(0.0)

    # Latest semester GPA (gpa_hk_truoc) & multi-semester cumulative GPA
    latest_gpa = raw.gpa_hk_truoc.astype(float)
    if {"gpa_hk1", "gpa_hk2", "gpa_hk3", "gpa_hk4"} <= set(raw.columns):
        cumulative_gpa = raw[["gpa_hk1", "gpa_hk2", "gpa_hk3", "gpa_hk4"]].mean(axis=1)
    else:
        # Derive cumulative prior GPA from diagnostic foundation (0..10 -> 0..4), failed prior courses & latest semester GPA
        diag_gpa = (raw.diem_chan_doan.astype(float) / 10.0) * 4.0 if "diem_chan_doan" in raw.columns else latest_gpa
        fail_pen = 0.25 * raw.mon_truot_hk_truoc.fillna(0.0) if "mon_truot_hk_truoc" in raw.columns else 0.0
        cumulative_gpa = (0.55 * latest_gpa + 0.45 * diag_gpa - fail_pen).clip(0.0, 4.0)

    features = pd.DataFrame({
        "absenceRate": absence_rate,
        "assignmentGrade": proc_grade,
        "cumulativeGpa": cumulative_gpa,
        "latestGpa": latest_gpa,
    })

    models = {}
    for target in ("y_nghi_hoc", "y_truot_mon"):
        y = labels[target]
        valid = features.notna().all(axis=1) & y.notna()
        train_rows, val_rows, test_rows = (valid & split.eq(s) for s in ("train", "validation", "test"))
        scaler = StandardScaler().fit(features[train_rows])
        model = LogisticRegression(max_iter=1000).fit(scaler.transform(features[train_rows]), y[train_rows])
        val_scores = model.predict_proba(scaler.transform(features[val_rows]))[:, 1]
        fpr, tpr, thresholds = roc_curve(y[val_rows], val_scores)
        threshold = float(thresholds[1 + np.argmax((tpr - fpr)[1:])])
        # Fold standardization into the coefficients used by the web application.
        weights = model.coef_[0] / scaler.scale_
        intercept = model.intercept_[0] - weights @ scaler.mean_
        test_scores = model.predict_proba(scaler.transform(features[test_rows]))[:, 1]
        np.testing.assert_allclose(test_scores, 1 / (1 + np.exp(-(features[test_rows] @ weights + intercept))))
        tn, fp, fn, tp = confusion_matrix(y[test_rows], test_scores >= threshold, labels=[0, 1]).ravel()
        models[target] = {
            "intercept": float(intercept),
            **dict(zip(FEATURES, map(float, weights))),
            "threshold": threshold,
            "center": dict(zip(FEATURES, map(float, scaler.mean_))),
            "train": int(train_rows.sum()),
            "validation": int(val_rows.sum()),
            "test": int(test_rows.sum()),
            "testAuc": float(roc_auc_score(y[test_rows], test_scores)),
            "testConfusion": dict(zip(("tn", "fp", "fn", "tp"), map(int, (tn, fp, fn, tp)))),
        }
    return models


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path, nargs="?", default=Path(r"C:\DulieuoD\DACN\Bo_du_lieu_AI_theo_nhanh.zip"))
    args = parser.parse_args()
    MODEL.write_text(json.dumps(train(args.archive), indent=2, allow_nan=False) + "\n", encoding="utf-8")
    print(f"[OK] Exported 4-feature warning_outcomes.json to {MODEL}")
