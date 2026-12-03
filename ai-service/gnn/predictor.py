import os
import json
import torch
import pandas as pd
from typing import Dict, Any, Optional
from gnn.explainer import StudentRiskExplainer, _fmt_sessions
from gnn.artifact_paths import resolve_artifacts

PROCESSED_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "data", "processed"))
MODELS_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "models"))


def load_assignment_issues(raw_dir):
    """Build issues from completed course records, grouped by the assignment's due week."""
    names = ("studentInfo", "assessments", "studentAssessment")
    paths = [os.path.join(raw_dir, name + ".csv") for name in names]
    if not all(os.path.isfile(path) for path in paths):
        return {}
    students, assignments, submissions = (pd.read_csv(path) for path in paths)
    keys = ["code_module", "code_presentation"]
    roster = students[["id_student", "final_result", *keys]].drop_duplicates()
    registration_path = os.path.join(raw_dir, "studentRegistration.csv")
    if os.path.isfile(registration_path):
        dates = pd.read_csv(registration_path)[["id_student", *keys, "date_unregistration"]]
        roster = roster.merge(dates.drop_duplicates(), on=["id_student", *keys], how="left")
    else:
        roster["date_unregistration"] = float("nan")
    tasks = assignments.loc[assignments.assessment_type.ne("Exam") & assignments.date.notna()]
    expected = roster.merge(tasks, on=keys)
    first = submissions.groupby(["id_student", "id_assessment"], as_index=False).date_submitted.min()
    records = expected.merge(first, on=["id_student", "id_assessment"], how="left", indicator=True)
    completed = roster.final_result.isin(["Pass", "Fail", "Distinction"]) | roster.date_unregistration.notna()
    issues = {int(student): [] for student in roster.loc[completed, "id_student"].unique()}
    for row in records.sort_values(["date", "id_assessment"]).to_dict("records"):
        if row["_merge"] == "left_only":
            if row["final_result"] not in ("Pass", "Fail", "Distinction") and not row["date"] <= row["date_unregistration"]:
                continue
            reason = "Chưa nộp bài tập"
        elif row["date_submitted"] > row["date"]:
            reason = "Nộp bài tập trễ"
        else:
            continue
        issues.setdefault(int(row["id_student"]), []).append({
            "week": max(1, int(row["date"]) // 7),
            "reason": reason,
        })
    return issues


class StudentRiskPredictor:
    def __init__(self):
        self.device = torch.device("cpu")
        self.model = None
        self.graph_data = None
        self.student_df = None
        self.explainer = None
        self._json_cache: Dict[str, Dict[str, Any]] = {}
        self._load_artifacts()

    def _load_artifacts(self):
        # Resolve once so graph, features, metrics and checkpoints share a bundle.
        self.artifact_bundle = resolve_artifacts()
        self._json_cache.clear()
        self.assignment_issues = load_assignment_issues(self.artifact_bundle.root / "data" / "raw")
        self.model = None
        self.graph_data = None
        self.student_df = None
        self.explainer = None

        try:
            self.explainer = StudentRiskExplainer(self.artifact_bundle)
            self.model = self.explainer.hgt_model
            self.graph_data = self.explainer.graph_data
            self.student_df = self.explainer.student_df
            if self.model is not None:
                print(f"[GNN] Loaded artifact bundle; validation={self.artifact_bundle.model_validation_status}, temporal_enabled={self.artifact_bundle.temporal_enabled}")
        except Exception as e:
            print(f"[WARN] Could not load HGT model checkpoint: {e}")

    def reload(self):
        self._load_artifacts()

    def get_benchmarks(self) -> Dict[str, Any]:
        return self._read_json("benchmark_summary.json")

    def get_early_warning_metrics(self) -> Dict[str, Any]:
        return self._read_json("early_warning_metrics.json")

    def get_ablation_metrics(self) -> Dict[str, Any]:
        return self._read_json("ablation_metrics.json")

    def get_calibration_metrics(self) -> Dict[str, Any]:
        return self._read_json("calibration_metrics.json")

    def get_feature_importance(self) -> Dict[str, Any]:
        return self._read_json("feature_importance.json")

    def get_data_quality(self) -> Dict[str, Any]:
        return self._read_json("data_quality_report.json")

    def _read_json(self, file_name: str) -> Dict[str, Any]:
        if file_name in self._json_cache:
            return self._json_cache[file_name]
        path = self.artifact_bundle.processed / file_name
        if os.path.exists(path):
            with open(path, "r", encoding="utf-8") as f:
                data = json.load(f)
            self._json_cache[file_name] = data
            return data
        return {}

    def explain_student(
        self,
        student_id: int,
        force_refresh: bool = False,
        allow_dynamic: bool = False,
        include_trajectory: bool = True,
        fast_bulk: bool = False,
    ) -> Dict[str, Any]:
        if self.explainer is None:
            self.explainer = StudentRiskExplainer()
        return self.explainer.explain_student(
            student_id,
            force_refresh=force_refresh,
            allow_dynamic=allow_dynamic,
            include_trajectory=include_trajectory,
            fast_bulk=fast_bulk,
        )

    def build_ego_graph(
        self,
        student_id: int,
        allow_dynamic: bool = False,
        include_peers: bool = True,
    ) -> Dict[str, Any]:
        if self.explainer is None:
            self.explainer = StudentRiskExplainer()
        return self.explainer.build_ego_graph(
            student_id=student_id,
            allow_dynamic=allow_dynamic,
            include_peers=include_peers,
        )

    def simulate_what_if(
        self,
        student_id: int,
        **kwargs: Any,
    ) -> Dict[str, Any]:
        if self.explainer is None:
            self.explainer = StudentRiskExplainer()
        return self.explainer.simulate_what_if(student_id=student_id, **kwargs)

    def predict_batch(self, items: list[Dict[str, Any]]) -> Dict[str, Any]:
        if self.explainer is None:
            self.explainer = StudentRiskExplainer()
        results = self.explainer.predict_batch(items)
        return {"count": len(results), "results": results}

    def update_attendance_and_predict(
        self,
        student_id: int,
        attended_sessions: float,
        total_sessions: int = 9,
        assignment_average_score: Optional[float] = None,
        submission_rate: Optional[float] = None,
        late_submission_rate: Optional[float] = None,
        gpa_cumulative: Optional[float] = None,
        gpa_latest: Optional[float] = None,
        allow_dynamic: bool = False,
        include_trajectory: bool = True,
        fast_bulk: bool = False,
    ) -> Dict[str, Any]:
        """
        Updates a student's weekly attendance (1.0 present, 0.5 late, 0.0 absent), exam/LMS scores,
        submission/late rates, and cumulative + latest GPA on the graph, then runs fresh GNN + XAI prediction.
        """
        if self.explainer is None:
            self.explainer = StudentRiskExplainer()
        self.explainer.update_attendance_in_memory(
            student_id=student_id,
            attended_sessions=attended_sessions,
            total_sessions=total_sessions,
            assignment_average_score=assignment_average_score,
            submission_rate=submission_rate,
            late_submission_rate=late_submission_rate,
            gpa_cumulative=gpa_cumulative,
            gpa_latest=gpa_latest,
            allow_dynamic=allow_dynamic,
        )
        return self.predict_risk(
            student_id,
            force_refresh=True,
            allow_dynamic=allow_dynamic,
            include_trajectory=include_trajectory,
            fast_bulk=fast_bulk,
        )

    def predict_risk(
        self,
        student_id: int,
        student_features: Optional[Dict[str, Any]] = None,
        force_refresh: bool = False,
        allow_dynamic: bool = False,
        include_trajectory: bool = True,
        fast_bulk: bool = False,
    ) -> Dict[str, Any]:
        if self.model is None or self.graph_data is None:
            self._load_artifacts()

        if self.model is not None and self.graph_data is not None and self.student_df is not None:
            if student_features and student_features.get("attendance_rate") is not None:
                if self.explainer is None:
                    self.explainer = StudentRiskExplainer()
                att_r = float(student_features["attendance_rate"])
                tot_s = int(student_features.get("total_sessions") or 9)
                att_s = round(att_r * tot_s, 2)
                self.explainer.update_attendance_in_memory(
                    student_id=student_id,
                    attended_sessions=att_s,
                    total_sessions=tot_s,
                    assignment_average_score=student_features.get("assignment_average_score"),
                    gpa_cumulative=student_features.get("gpa"),
                    gpa_latest=student_features.get("gpa_latest", student_features.get("gpa")),
                    allow_dynamic=allow_dynamic,
                )
                force_refresh = True

            xai_report = self.explain_student(
                student_id,
                force_refresh=force_refresh,
                allow_dynamic=allow_dynamic,
                include_trajectory=include_trajectory,
                fast_bulk=fast_bulk,
            )
            node_idx = xai_report["graph_node_idx"]
            row = self.student_df.iloc[node_idx]

            risk_prob = xai_report["risk_score"]
            risk_level = xai_report["risk_level"]

            att_rate = float(xai_report.get("attendance_rate", row.get("attendance_rate", 0.889)))
            attended_sessions = float(xai_report.get("attended_sessions", row.get("attended_sessions", 8.0)))
            total_sessions = int(xai_report.get("total_sessions", row.get("total_sessions", 9)))
            absent_sessions = float(xai_report.get("absent_sessions", row.get("absent_sessions", 1.0)))

            avg_score = float(row["avg_score"])
            sub_rate = float(row["submission_rate"])
            late_rate = float(row["late_submission_rate"])
            clicks = int(row["total_clicks"])
            prev_attempts = int(row["num_of_prev_attempts"])
            active_days = int(row["active_days"]) if "active_days" in row.index and pd.notna(row["active_days"]) else None
            gpa_cum = float(row.get("gpa_cumulative", min(4.0, max(0.5, (avg_score / 100.0) * 4.0))))
            gpa_lat = float(row.get("gpa_latest", gpa_cum))

            reasons = []
            if att_rate < 0.80:
                reasons.append(
                    f"Điểm chuyên cần đạt {_fmt_sessions(attended_sessions)}/{total_sessions} buổi "
                    f"(mất {_fmt_sessions(absent_sessions)} buổi, đạt {att_rate*100:.0f}% < 80% quy định dự thi)"
                )
            elif absent_sessions >= 0.5:
                reasons.append(
                    f"Đã mất {_fmt_sessions(absent_sessions)}/{total_sessions} điểm buổi học do đi muộn/vắng "
                    f"(chuyên cần {att_rate*100:.0f}%)"
                )

            if avg_score < 50.0:
                reasons.append(f"Điểm trung bình kiểm tra & bài tập thấp ({avg_score / 10.0:.1f}/10, bao gồm 0đ cho bài vắng/chưa nộp)")
            elif avg_score < 60.0:
                reasons.append(f"Điểm trung bình kiểm tra & bài tập ({avg_score / 10.0:.1f}/10) dưới ngưỡng an toàn")

            if gpa_lat < 2.0 or gpa_cum < 2.0:
                reasons.append(f"Nền tảng GPA thấp (TB các kỳ: {gpa_cum:.2f}/4.0 · Kỳ gần nhất: {gpa_lat:.2f}/4.0)")
            elif (gpa_cum - gpa_lat) >= 0.35:
                reasons.append(f"GPA kỳ gần nhất ({gpa_lat:.2f}) sụt giảm so với trung bình các kỳ ({gpa_cum:.2f})")

            if sub_rate < 0.75:
                reasons.append(f"Tỷ lệ hoàn thành kiểm tra/bài tập đạt {sub_rate*100:.0f}% (còn bài vắng thi hoặc chưa nộp LMS)")
            if late_rate > 0.25:
                reasons.append(f"Tỷ lệ nộp bài tập LMS trễ hạn cao ({late_rate*100:.0f}%)")

            for sub_edge in xai_report.get("subgraph_explanations", []):
                if sub_edge["explanation"] not in reasons:
                    reasons.append(sub_edge["explanation"])

            if prev_attempts > 0:
                reasons.append(f"Đã từng học lại / thi lại học phần này ({prev_attempts} lần)")

            weak_raw = str(row.get("weak_concepts", ""))
            weak_concepts = [w for w in weak_raw.split("|") if w and w != "nan"]
            is_live_node = bool(self.explainer is not None and int(node_idx) in self.explainer._live_synced_nodes)
            if is_live_node and risk_prob < 0.40 and att_rate >= 0.80 and avg_score >= 60.0 and sub_rate >= 0.85:
                weak_concepts = []
            elif not weak_concepts and risk_prob >= 0.40:
                weak_concepts = ["Đệ quy & Quy nạp (Recursion)"]

            return {
                "student_id": student_id,
                "graph_node_idx": int(node_idx),
                "model_used": "StudentRiskHGT + composite warning rules + GNNExplainer",
                "name": student_features.get("name", f"Sinh viên #{student_id}") if student_features else f"Sinh viên #{student_id}",
                "course_module": str(row["code_module"]),
                "gpa": round(gpa_cum, 2),
                "gpa_latest": round(gpa_lat, 2),
                "attendance_rate": round(att_rate, 3),
                "attended_sessions": round(attended_sessions, 2),
                "total_sessions": total_sessions,
                "absent_sessions": round(absent_sessions, 2),
                "avg_assignment_score": round(avg_score, 2),
                "submission_rate": f"{sub_rate*100:.0f}%",
                "late_submission_rate": f"{late_rate*100:.0f}%",
                "total_vle_clicks": clicks,
                "vle_active_days": active_days,
                "risk_score": round(risk_prob, 4),
                "risk_score_kind": "composite_warning_score_not_calibrated_probability",
                "model_validation_status": self.artifact_bundle.model_validation_status,
                "trajectory_kind": xai_report.get("trajectory_kind", "unavailable"),
                "risk_level": risk_level,
                "reasons": reasons if reasons else ["Chuyên cần, GPA và tiến độ kiểm tra/bài tập ổn định"],
                "weak_concepts": weak_concepts,
                "assignment_issues": None if is_live_node else self.assignment_issues.get(student_id),
                "feature_attributions": xai_report.get("feature_attributions", []),
                "subgraph_explanations": xai_report.get("subgraph_explanations", []),
                "early_warning_trajectory": xai_report.get("early_warning_trajectory", []),
                "ego_graph": xai_report.get("ego_graph"),
            }

        raise RuntimeError("GNN model artifacts are unavailable; prediction cannot be produced")
