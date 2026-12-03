import os
import json
import torch
import pandas as pd
import numpy as np
from sklearn.model_selection import train_test_split
from torch_geometric.data import HeteroData
from gnn.data_quality import clean_table, fit_outlier_caps
from gnn.causal_data import assessment_weeks, event_week

RAW_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "data", "raw"))
PROCESSED_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "data", "processed"))

CONCEPTS = [
    "Con trỏ & Quản lý bộ nhớ (Pointers & Memory)",
    "Đệ quy & Quy nạp (Recursion)",
    "Cấu trúc dữ liệu tuyến tính (Stack & Queue)",
    "Cây & Đồ thị (Trees & Graphs)"
]

# Student node feature order (index positions are relied upon by temporal_model, explainer & ablation)
STUDENT_FEATURE_COLS = [
    "studied_credits_norm",   # 0
    "num_of_prev_attempts",   # 1
    "attendance_rate",        # 2
    "avg_score_norm",         # 3
    "submission_rate",        # 4
    "late_submission_rate",   # 5
    "total_clicks_norm",      # 6
    "active_days_norm",       # 7 (distinct VLE active days, P98-capped on train)
    "gpa_cumulative_norm",    # 8 (mean GPA across all prior semesters / 4.0)
    "gpa_latest_norm",        # 9 (most recent prior semester GPA / 4.0)
]

PEER_SIMILARITY_COLS = [
    "studied_credits_norm",
    "num_of_prev_attempts",
]


def _build_leakage_free_peer_edges(
    tabular_df: pd.DataFrame,
    train_mask_np: np.ndarray,
    k_neighbors: int = 4,
) -> tuple[list[int], list[int], list[list[float]], list[int]]:
    """
    Constructs k-NN peer co-learning edges ('student', 'peer_similar', 'student') within each course module.
    Only admission-time credits/prior attempts are used. Full-term attendance,
    submissions or reconstructed GPA must not determine week1 topology.
    Standardization is fitted on training students only.
    """
    if len(tabular_df) < 3:
        return [], [], [], []

    raw_mat = tabular_df[PEER_SIMILARITY_COLS].values.astype(np.float32)
    train_mat = raw_mat[train_mask_np] if train_mask_np.any() else raw_mat
    mean = train_mat.mean(axis=0, keepdims=True)
    std = np.where(train_mat.std(axis=0, keepdims=True) < 1e-6, 1.0, train_mat.std(axis=0, keepdims=True))
    z_mat = (raw_mat - mean) / std
    norms = np.linalg.norm(z_mat, axis=1, keepdims=True)
    z_norm = z_mat / np.maximum(norms, 1e-6)

    src_list: list[int] = []
    dst_list: list[int] = []
    attr_list: list[list[float]] = []
    week_list: list[int] = []

    for _, grp in tabular_df.groupby("code_module"):
        node_indices = grp["node_idx"].values.astype(int)
        n_mod = len(node_indices)
        if n_mod <= 1:
            continue
        k = min(k_neighbors, n_mod - 1)
        sub_z = z_norm[node_indices]
        sim_matrix = sub_z @ sub_z.T
        np.fill_diagonal(sim_matrix, -2.0)

        top_k_local = np.argpartition(-sim_matrix, kth=k - 1, axis=1)[:, :k]
        for local_i in range(n_mod):
            u = int(node_indices[local_i])
            nbr_locals = top_k_local[local_i]
            for local_j in nbr_locals:
                v = int(node_indices[local_j])
                sim_val = float(np.clip((sim_matrix[local_i, local_j] + 1.0) / 2.0, 0.05, 1.0))
                src_list.append(u)
                dst_list.append(v)
                attr_list.append([round(sim_val, 4)])
                week_list.append(1)

    return src_list, dst_list, attr_list, week_list


def build_heterogeneous_graph(raw_dir: str = RAW_DIR, output_dir: str = PROCESSED_DIR, force_regen: bool = False,
                              split_strategy: str = "stratified") -> HeteroData:
    os.makedirs(output_dir, exist_ok=True)

    required = (
        "courses.csv", "vle.csv", "assessments.csv", "studentInfo.csv",
        "studentRegistration.csv", "studentAssessment.csv", "studentVle.csv",
        "studentAttendance.csv",
    )
    missing = [name for name in required if not os.path.isfile(os.path.join(raw_dir, name))]
    if missing:
        raise FileNotFoundError(f"Missing raw CSVs: {', '.join(missing)}")

    # Load & clean tables
    courses_df = clean_table("courses", pd.read_csv(os.path.join(raw_dir, "courses.csv"))).drop_duplicates(subset=["code_module"]).reset_index(drop=True)
    vle_df = clean_table("vle", pd.read_csv(os.path.join(raw_dir, "vle.csv"))).drop_duplicates(subset=["id_site"]).reset_index(drop=True)
    assessments_df = clean_table("assessments", pd.read_csv(os.path.join(raw_dir, "assessments.csv"))).drop_duplicates(subset=["id_assessment"]).reset_index(drop=True)
    students_df = clean_table("studentInfo", pd.read_csv(os.path.join(raw_dir, "studentInfo.csv"))).drop_duplicates(subset=["id_student"]).sort_values("id_student").reset_index(drop=True)
    student_assessments_df = clean_table("studentAssessment", pd.read_csv(os.path.join(raw_dir, "studentAssessment.csv")))
    student_vle_df = clean_table("studentVle", pd.read_csv(os.path.join(raw_dir, "studentVle.csv")))
    student_att_df = clean_table("studentAttendance", pd.read_csv(os.path.join(raw_dir, "studentAttendance.csv")))

    if "score" in student_assessments_df.columns:
        student_assessments_df["score"] = student_assessments_df["score"].fillna(0.0)
    if "date" in assessments_df.columns:
        assessments_df["date"] = assessments_df["date"].fillna(220.0)
    else:
        assessments_df["date"] = 220.0
    if "weight" in assessments_df.columns:
        assessments_df["weight"] = assessments_df["weight"].fillna(20.0)
    else:
        assessments_df["weight"] = 20.0
    if "concept_idx" not in assessments_df.columns:
        assessments_df["concept_idx"] = [i % len(CONCEPTS) for i in range(len(assessments_df))]
    if "week_from" in vle_df.columns:
        vle_df["week_from"] = vle_df["week_from"].fillna(1.0)
    else:
        vle_df["week_from"] = 1.0
    if "concept_idx" not in vle_df.columns:
        vle_df["concept_idx"] = [(i // 3) % len(CONCEPTS) for i in range(len(vle_df))]

    # Map IDs to continuous 0-based indices
    student_ids = students_df["id_student"].tolist()
    student_id_map = {int(id_): idx for idx, id_ in enumerate(student_ids)}
    course_id_map = {str(id_): idx for idx, id_ in enumerate(courses_df["code_module"].tolist())}
    lesson_id_map = {int(id_): idx for idx, id_ in enumerate(vle_df["id_site"].tolist())}
    assessment_id_map = {int(id_): idx for idx, id_ in enumerate(assessments_df["id_assessment"].tolist())}

    # Merge assessment deadlines to check late submissions
    sa_merged = student_assessments_df.merge(
        assessments_df[["id_assessment", "date", "weight", "concept_idx"]],
        on="id_assessment",
        how="inner",
    )
    sa_merged["is_late"] = (sa_merged["date_submitted"] > sa_merged["date"]).astype(int)
    sa_merged["week"], sa_merged["score_week"] = assessment_weeks(sa_merged)
    student_vle_df["week"] = event_week(student_vle_df["date"])

    # Pre-group tables by id_student for O(N) feature engineering on 3,000+ students
    sa_by_student = dict(tuple(sa_merged.groupby("id_student"))) if len(sa_merged) > 0 else {}
    vle_by_student = dict(tuple(student_vle_df.groupby("id_student"))) if len(student_vle_df) > 0 else {}
    att_by_student = dict(tuple(student_att_df.groupby("id_student"))) if len(student_att_df) > 0 else {}
    total_ass_by_module = assessments_df.groupby("code_module")["id_assessment"].count().to_dict()

    tabular_rows = []
    has_gpa_cum_col = "gpa_cumulative" in students_df.columns
    has_gpa_lat_col = "gpa_latest" in students_df.columns
    sem_col_names = [c for c in ("gpa_hk1", "gpa_hk2", "gpa_hk3", "gpa_hk4") if c in students_df.columns]

    for s_row in students_df.to_dict("records"):
        s_id = int(s_row["id_student"])
        s_sa = sa_by_student.get(s_id)
        s_vle = vle_by_student.get(s_id)
        s_att = att_by_student.get(s_id)

        total_sessions = len(s_att) if s_att is not None and len(s_att) > 0 else 0
        attended_sessions = float(s_att["attended"].sum()) if s_att is not None and len(s_att) > 0 else 0.0
        absent_sessions = max(0.0, total_sessions - attended_sessions)
        attendance_rate = attended_sessions / float(max(1, total_sessions))

        total_course_assessments = int(total_ass_by_module.get(s_row["code_module"], 1))
        sub_count = len(s_sa) if s_sa is not None else 0
        submission_rate = min(1.0, sub_count / max(1, total_course_assessments))
        avg_score = float(s_sa["score"].sum()) / max(1, total_course_assessments) if sub_count > 0 else 0.0
        late_rate = float(s_sa["is_late"].mean()) if sub_count > 0 else 1.0

        total_clicks = int(s_vle["sum_click"].sum()) if s_vle is not None and len(s_vle) > 0 else 0
        lessons_watched = int(s_vle["id_site"].nunique()) if s_vle is not None and len(s_vle) > 0 else 0
        active_days = int(s_vle["date"].nunique()) if s_vle is not None and len(s_vle) > 0 else 0

        valid_sems = [float(s_row[c]) for c in sem_col_names if pd.notna(s_row.get(c))]
        if has_gpa_cum_col and pd.notna(s_row.get("gpa_cumulative")):
            gpa_cum = float(s_row["gpa_cumulative"])
        elif valid_sems:
            gpa_cum = float(np.mean(valid_sems))
        else:
            gpa_cum = 0.0  # Missing-value sentinel, never fabricate prior GPA from current scores.

        if has_gpa_lat_col and pd.notna(s_row.get("gpa_latest")):
            gpa_lat = float(s_row["gpa_latest"])
        elif valid_sems:
            gpa_lat = float(valid_sems[-1])
        else:
            gpa_lat = gpa_cum

        weak_concepts = []
        for c_idx, c_name in enumerate(CONCEPTS):
            c_sa = s_sa[s_sa["concept_idx"] == c_idx] if s_sa is not None else None
            c_att = s_att[s_att["concept_idx"] == c_idx] if (s_att is not None and "concept_idx" in s_att.columns) else None
            missed_concept_classes = float((1.0 - c_att["attended"]).clip(lower=0.0).sum()) if (c_att is not None and len(c_att) > 0) else 0.0
            if c_sa is None or len(c_sa) == 0 or float(c_sa["score"].mean()) < 55.0 or missed_concept_classes >= 1.5:
                weak_concepts.append(c_name)

        is_at_risk = 1 if s_row["final_result"] in ["Fail", "Withdrawn"] else 0

        tabular_rows.append({
            "id_student": s_id,
            "node_idx": student_id_map[s_id],
            "code_module": s_row["code_module"],
            "gender_code": 1.0 if s_row.get("gender") == "F" else 0.0,
            "studied_credits_norm": float(s_row.get("studied_credits", 60.0)) / 120.0,
            "num_of_prev_attempts": float(s_row.get("num_of_prev_attempts", 0.0)),
            "total_sessions": total_sessions,
            "attended_sessions": round(attended_sessions, 2),
            "absent_sessions": round(absent_sessions, 2),
            "attendance_rate": round(attendance_rate, 3),
            "avg_score_norm": min(1.0, avg_score / 100.0),
            "avg_score": round(min(100.0, avg_score), 1),
            "submission_rate": round(submission_rate, 3),
            "late_submission_rate": round(late_rate, 3),
            "total_clicks": total_clicks,
            "total_clicks_norm": min(1.0, total_clicks / 100.0),
            "lessons_watched": lessons_watched,
            "active_days": active_days,
            "gpa_cumulative": round(gpa_cum, 2),
            "gpa_latest": round(gpa_lat, 2),
            "gpa_cumulative_norm": round(float(np.clip(gpa_cum / 4.0, 0.0, 1.0)), 4),
            "gpa_latest_norm": round(float(np.clip(gpa_lat / 4.0, 0.0, 1.0)), 4),
            "weak_concepts": "|".join(weak_concepts[:2]) if weak_concepts else "",
            "is_at_risk": is_at_risk,
        })

    tabular_df = pd.DataFrame(tabular_rows)

    # Stratified Train / Val / Test split (70% / 15% / 15%)
    indices = np.arange(len(tabular_df))
    labels = tabular_df["is_at_risk"].values
    if split_strategy == "course_holdout":
        modules = sorted(tabular_df["code_module"].unique())
        if len(modules) < 3:
            raise ValueError("course_holdout needs at least 3 distinct modules")
        # Fixed group assignment independent of outcomes; no same-module peers cross splits.
        test_idx = indices[tabular_df.code_module.eq(modules[-1])]
        val_idx = indices[tabular_df.code_module.eq(modules[-2])]
        train_idx = indices[~tabular_df.code_module.isin(modules[-2:])]
        for selected in (train_idx, val_idx, test_idx):
            if len(np.unique(labels[selected])) < 2:
                raise ValueError("Each course holdout must contain both labels to evaluate AUC")
    elif split_strategy == "stratified":
        train_idx, temp_idx, _, temp_y = train_test_split(indices, labels, test_size=0.30, stratify=labels, random_state=42)
        val_idx, test_idx = train_test_split(temp_idx, test_size=0.50, stratify=temp_y, random_state=42)
    else:
        raise ValueError("Unknown split strategy")

    train_mask = torch.zeros(len(tabular_df), dtype=torch.bool)
    val_mask = torch.zeros(len(tabular_df), dtype=torch.bool)
    test_mask = torch.zeros(len(tabular_df), dtype=torch.bool)
    train_mask[train_idx] = True
    val_mask[val_idx] = True
    test_mask[test_idx] = True

    tabular_df["split"] = "train"
    tabular_df.loc[val_idx, "split"] = "val"
    tabular_df.loc[test_idx, "split"] = "test"

    # Outlier capping at P98 fitted on TRAIN only, then min-max to [0, 1]
    caps = fit_outlier_caps(tabular_df, ["active_days"], fit_mask=train_mask.numpy())
    active_days_cap = max(1.0, caps.get("active_days", 1.0))
    tabular_df["active_days_norm"] = (
        tabular_df["active_days"].clip(upper=active_days_cap) / active_days_cap
    ).round(4)
    with open(os.path.join(output_dir, "feature_scaling.json"), "w", encoding="utf-8") as f:
        json.dump({"active_days_cap": active_days_cap, "quantile": 0.98, "fitted_on": "train"}, f, indent=2)

    tabular_df.to_csv(os.path.join(output_dir, "student_features.csv"), index=False)

    # Build HeteroData
    data = HeteroData()
    data.causal_pipeline_version = 2
    data.split_strategy = split_strategy

    # 1. Student Nodes [N_sv, 10]
    data["student"].x = torch.tensor(tabular_df[STUDENT_FEATURE_COLS].values, dtype=torch.float)
    data["student"].y = torch.tensor(labels, dtype=torch.long)
    data["student"].train_mask = train_mask
    data["student"].val_mask = val_mask
    data["student"].test_mask = test_mask
    data["student"].num_nodes = len(tabular_df)

    # 2. Course Nodes [N_mh, 2] - Historical fail rate strictly on TRAIN split
    train_only_df = tabular_df.iloc[train_idx]
    course_feats = []
    for _, c_row in courses_df.iterrows():
        m = str(c_row["code_module"])
        m_students = train_only_df[train_only_df["code_module"] == m]
        hist_fail_rate = float(m_students["is_at_risk"].mean()) if len(m_students) > 0 else 0.3
        course_feats.append([float(c_row.get("module_presentation_length", 240.0)) / 260.0, hist_fail_rate])
    data["course"].x = torch.tensor(course_feats, dtype=torch.float)
    data["course"].num_nodes = len(course_id_map)

    # 3. Lesson Nodes (VLE) [N_bl, 2]
    act_types = {a: i / max(1.0, float(vle_df["activity_type"].nunique())) for i, a in enumerate(vle_df["activity_type"].unique())}
    vle_feats = [
        [float(v_row["week_from"]) / 16.0, act_types.get(v_row["activity_type"], 0.0)]
        for v_row in vle_df.to_dict("records")
    ]
    data["lesson"].x = torch.tensor(vle_feats, dtype=torch.float)
    data["lesson"].num_nodes = len(lesson_id_map)

    # 4. Assignment Nodes [N_bt, 3] - Avg score strictly on TRAIN split students
    train_student_ids = set(train_only_df["id_student"].tolist())
    sa_train_mean = sa_merged[sa_merged["id_student"].isin(train_student_ids)].groupby("id_assessment")["score"].mean().to_dict()
    ass_feats = [
        [
            float(a_row["weight"]) / 40.0,
            float(a_row["date"]) / 240.0,
            0.0,  # Full-term training score averages are unavailable before release.
        ]
        for a_row in assessments_df.to_dict("records")
    ]
    data["assignment"].x = torch.tensor(ass_feats, dtype=torch.float)
    data["assignment"].num_nodes = len(assessment_id_map)

    # 5. Concept Nodes [N_kc, 4]
    data["concept"].x = torch.eye(len(CONCEPTS), dtype=torch.float)
    data["concept"].num_nodes = len(CONCEPTS)

    # === EDGES & REVERSE EDGES ===
    def add_bi_edge(src_type, rel, dst_type, src_list, dst_list, edge_attr=None, edge_week=None):
        edge_index = torch.tensor([src_list, dst_list], dtype=torch.long)
        rev_edge_index = torch.tensor([dst_list, src_list], dtype=torch.long)
        data[src_type, rel, dst_type].edge_index = edge_index
        data[dst_type, f"rev_{rel}", src_type].edge_index = rev_edge_index
        if edge_attr is not None:
            data[src_type, rel, dst_type].edge_attr = edge_attr
            data[dst_type, f"rev_{rel}", src_type].edge_attr = edge_attr
        if edge_week is not None:
            w_tensor = torch.tensor(edge_week, dtype=torch.long)
            data[src_type, rel, dst_type].edge_week = w_tensor
            data[dst_type, f"rev_{rel}", src_type].edge_week = w_tensor

    # 1. student <-> enrolled <-> course
    enrolled_src = [student_id_map[int(s_id)] for s_id in students_df["id_student"]]
    enrolled_dst = [course_id_map[str(c_id)] for c_id in students_df["code_module"]]
    add_bi_edge("student", "enrolled", "course", enrolled_src, enrolled_dst)

    # 2. Vectorized student <-> watched <-> lesson
    vle_valid = student_vle_df[
        student_vle_df["id_student"].isin(student_id_map) & student_vle_df["id_site"].isin(lesson_id_map)
    ]
    if len(vle_valid) > 0:
        watched_src = vle_valid["id_student"].map(student_id_map).tolist()
        watched_dst = vle_valid["id_site"].map(lesson_id_map).tolist()
        watched_attr = torch.tensor(
            np.minimum(1.0, vle_valid["sum_click"].values.astype(np.float32) / 20.0)[:, None],
            dtype=torch.float,
        )
        watched_week = vle_valid["week"].astype(int).tolist()
        add_bi_edge("student", "watched", "lesson", watched_src, watched_dst, watched_attr, watched_week)

    # 3. Vectorized student <-> submitted / failed / passed <-> assignment
    sa_valid = sa_merged[
        sa_merged["id_student"].isin(student_id_map) & sa_merged["id_assessment"].isin(assessment_id_map)
    ]
    if len(sa_valid) > 0:
        sub_src = sa_valid["id_student"].map(student_id_map).tolist()
        sub_dst = sa_valid["id_assessment"].map(assessment_id_map).tolist()
        sub_attr = torch.tensor(
            np.column_stack([
                sa_valid["score"].values.astype(np.float32) / 100.0,
                sa_valid["is_late"].values.astype(np.float32),
            ]),
            dtype=torch.float,
        )
        sub_week = sa_valid["week"].astype(int).tolist()
        add_bi_edge("student", "submitted", "assignment", sub_src, sub_dst, sub_attr, sub_week)

        fail_mask = (sa_valid["score"] < 55.0) | (sa_valid["is_late"] == 1)
        sa_fail = sa_valid[fail_mask]
        if len(sa_fail) > 0:
            add_bi_edge(
                "student", "failed", "assignment",
                sa_fail["id_student"].map(student_id_map).tolist(),
                sa_fail["id_assessment"].map(assessment_id_map).tolist(),
                edge_week=np.where(sa_fail["is_late"] == 1, sa_fail["week"], sa_fail["score_week"]).astype(int).tolist(),
            )
        sa_pass = sa_valid[~fail_mask]
        if len(sa_pass) > 0:
            add_bi_edge(
                "student", "passed", "assignment",
                sa_pass["id_student"].map(student_id_map).tolist(),
                sa_pass["id_assessment"].map(assessment_id_map).tolist(),
                edge_week=sa_pass["score_week"].astype(int).tolist(),
            )

    # 4. assignment <-> tests <-> concept
    tests_src = [assessment_id_map[int(r["id_assessment"])] for r in assessments_df.to_dict("records")]
    tests_dst = [int(r["concept_idx"]) % len(CONCEPTS) for r in assessments_df.to_dict("records")]
    add_bi_edge("assignment", "tests", "concept", tests_src, tests_dst)

    # 5. lesson <-> teaches <-> concept
    teaches_src = [lesson_id_map[int(r["id_site"])] for r in vle_df.to_dict("records")]
    teaches_dst = [int(r["concept_idx"]) % len(CONCEPTS) for r in vle_df.to_dict("records")]
    add_bi_edge("lesson", "teaches", "concept", teaches_src, teaches_dst)

    # 6. student <-> peer_similar <-> student (Zero-leakage k-NN co-learning graph)
    peer_src, peer_dst, peer_attr, peer_week = _build_leakage_free_peer_edges(
        tabular_df, train_mask.numpy(), k_neighbors=4
    )
    if peer_src:
        add_bi_edge(
            "student", "peer_similar", "student",
            peer_src, peer_dst,
            torch.tensor(peer_attr, dtype=torch.float),
            peer_week,
        )

    out_file = os.path.join(output_dir, "graph.pt")
    torch.save(data, out_file)
    print(f"[OK] Bidirectional Fair Heterogeneous Graph ({len(tabular_df)} students, with Peer Edges) saved to: {out_file}")
    print(f"[INFO] Student features saved to: {os.path.join(output_dir, 'student_features.csv')}")
    return data


if __name__ == "__main__":
    build_heterogeneous_graph(force_regen=True)
