"""Train independent one-column classifiers and publish their evaluation in the vault."""
import ast
import json
import re
from io import BytesIO
from pathlib import Path
from zipfile import ZipFile

import joblib
import pandas as pd
from sklearn.impute import SimpleImputer
from sklearn.metrics import f1_score
from sklearn.model_selection import GroupShuffleSplit
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import OneHotEncoder
from sklearn.tree import DecisionTreeClassifier

ROOT = Path(__file__).resolve().parents[2]
DATA = ROOT.parent / "datasets_extracted"
MODELS = ROOT / "ai-service/data/field_models"
NOTES = ROOT / "knowledge-vault/ml-experiments/tung-truong"


def split_groups(groups):
    split = pd.Series("train", index=groups.index)
    for part, fraction in [("test", .2), ("validation", .1875)]:
        subset = groups[split == "train"]
        _, held = next(GroupShuffleSplit(n_splits=1, test_size=fraction, random_state=42)
                       .split(subset, groups=subset))
        split.loc[subset.index[held]] = part
    return split


def train(branch, features, targets, split):
    assert features.index.is_unique and split.index.equals(features.index)
    assert set(split) == {"train", "validation", "test"}
    folder = MODELS / branch
    folder.mkdir(parents=True, exist_ok=True)
    lines = [f"# {branch}", "", "Mỗi tệp mô hình nhận đúng một trường. F1-macro tính riêng trên từng tập.", "",
             "| Trường | Nhãn | Train | Validation | F1 validation | Test | F1 test |",
             "|---|---|---:|---:|---:|---:|---:|"]
    for field in features:
        x = features[[field]]
        for target, y in targets.items():
            assert y.index.equals(x.index)
            train_rows = split.eq("train") & y.notna()
            steps = [SimpleImputer(strategy="median", add_indicator=True)]
            if not pd.api.types.is_numeric_dtype(x[field]):
                steps = [SimpleImputer(strategy="most_frequent"), OneHotEncoder(handle_unknown="ignore")]
            model = make_pipeline(*steps, DecisionTreeClassifier(max_depth=4, min_samples_leaf=5, random_state=42))
            model.fit(x[train_rows], y[train_rows])
            slug = re.sub(r'[^\w.-]+', '_', field).strip('_')
            path = folder / f"{slug}--{target}.joblib"
            joblib.dump(model, path, compress=3)
            loaded = joblib.load(path)
            assert list(loaded.feature_names_in_) == [field]
            line = f"| {field} | {target} | {train_rows.sum()} |"
            for part in ["validation", "test"]:
                mask = split.eq(part) & y.notna()
                score = f1_score(y[mask], loaded.predict(x[mask]), average="macro")
                line += f" {mask.sum()} | {score:.3f} |"
            lines.append(line)
    NOTES.mkdir(parents=True, exist_ok=True)
    (NOTES / f"{branch}.md").write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(branch, len(features.columns), flush=True)


def synthetic():
    with ZipFile(ROOT.parent / "Bo_du_lieu_AI_theo_nhanh.zip") as z:
        assert z.testzip() is None
        files = {Path(n).name: z.read(n) for n in z.namelist()}
    tables = {Path(n).stem: pd.read_csv(BytesIO(raw)) for n, raw in files.items() if n.endswith(".csv")}
    m = json.loads(files["manifest.json"])
    def indexed(name):
        return tables[name].set_index("ma_mau", verify_integrity=True).sort_index()
    split = indexed("ChiaTap")
    ids = indexed("DinhDanh")
    assert len(ids) == m["records"] and ids.ma_sv.is_unique and ids.ma_sv.equals(split.ma_sv)
    combined = indexed("X_features")
    labels = indexed("NhanKetQua")[m["targets"]]
    fields = [f for group in m["branch_features"].values() for f in group]
    assert len(set(fields)) == len(fields) and set(fields) == set(combined)
    for branch, columns in m["branch_features"].items():
        x = indexed(branch)[columns]
        pd.testing.assert_frame_equal(x, combined[columns])
        train(branch, x, labels, split.tap)


def historical():
    processed = ROOT / "ai-service/gnn/data/processed"
    df = pd.read_csv(processed / "student_features.csv").set_index("id_student", verify_integrity=True)
    baseline = ast.parse((ROOT / "ai-service/gnn/baseline.py").read_text(encoding="utf-8"))
    fields = next(ast.literal_eval(n.value) for n in baseline.body if isinstance(n, ast.Assign)
                  and getattr(n.targets[0], "id", "") == "FEATURE_COLS")
    train("EduGuard", df[fields], df[["is_at_risk"]], df.split.replace("val", "validation"))
    import torch
    df = df.sort_index()
    seq = torch.load(processed / "weekly_sequences.pt", map_location="cpu", weights_only=True)
    channels = ["weekly_clicks_norm", "cumulative_clicks_norm", "weekly_score_norm",
                "cumulative_late_ratio", "cumulative_attendance_rate", "cumulative_active_days_norm"]
    seq = seq[:, :, :len(channels)]
    assert tuple(seq.shape) == (len(df), 16, len(channels))
    for week in [2, 4, 8, 12, 16]:
        weekly = pd.DataFrame(seq[:, week-1, :].numpy(), index=df.index, columns=channels)
        train(f"EduGuard-Tuan-{week}", weekly, df[["is_at_risk"]], df.split.replace("val", "validation"))
    dropout = pd.read_csv(DATA / "uci_dropout_predict/data.csv", sep=";").drop_duplicates()
    train("UCI-Dropout", dropout.drop(columns="Target"), dropout[["Target"]],
          split_groups(dropout.index.to_series()))
    for subject in ["mat", "por"]:
        df = pd.read_csv(DATA / f"uci_student_performance/student-{subject}.csv", sep=";").drop_duplicates()
        group = df["school sex age address famsize Pstatus Medu Fedu Mjob Fjob reason nursery internet".split()]
        train(f"UCI-{subject}", df.drop(columns="G3"), {"G3_lt_10": (df.G3 < 10).astype(int)},
              split_groups(pd.util.hash_pandas_object(group, index=False)))
    base = DATA / "oulad_full"
    keys = ["code_module", "code_presentation", "id_student"]
    info = pd.read_csv(base / "studentInfo.csv").drop_duplicates()
    reg = pd.read_csv(base / "studentRegistration.csv")
    df = info.merge(reg[keys + ["date_registration"]], on=keys, validate="one_to_one")
    ass = pd.read_csv(base / "studentAssessment.csv").merge(pd.read_csv(base / "assessments.csv"),
                                                             on="id_assessment", validate="many_to_one")
    for column in ['date_submitted', 'score']:
        ass[column] = pd.to_numeric(ass[column], errors='coerce')
    scores = ass.groupby(keys).agg(mean_score=("score","mean"), num_assessments=("id_assessment","count"),
                                   mean_submit_day=("date_submitted","mean"))
    parts = [chunk.groupby(keys).agg(total_clicks=("sum_click","sum"), vle_events=("id_site","count"))
             for chunk in pd.read_csv(base / "studentVle.csv", chunksize=500000)]
    clicks = pd.concat(parts).groupby(level=keys).sum()
    df = df.join(scores, on=keys).join(clicks, on=keys)
    train("OULAD", df.drop(columns=["id_student","final_result"]),
          {"fail_withdrawn": df.final_result.isin(["Fail","Withdrawn"]).astype(int)}, split_groups(df.id_student))


if __name__ == "__main__":
    synthetic()
    historical()


