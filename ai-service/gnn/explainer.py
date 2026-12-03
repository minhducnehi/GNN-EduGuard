from gnn.causal_data import cannot_reach_attendance_threshold
import os
import sys
import threading
import torch
import pandas as pd
import numpy as np
from typing import Dict, Any, List, Optional
from gnn.models.hgt_model import StudentRiskHGT
from gnn.temporal_model import TemporalHGTModel, attendance_channels
from gnn.build_graph import CONCEPTS
from gnn.artifact_paths import resolve_artifacts, validate_loaded_shapes

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")

PROCESSED_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "data", "processed"))
MODELS_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "models"))

# 10 Fair Pedagogical, Attendance, GPA & Behavioral Features (Demographic gender_code excluded)
FEATURE_METADATA = [
    ("studied_credits_norm", "Khối lượng tín chỉ đăng ký", True),
    ("num_of_prev_attempts", "Số lần học lại / thi lại trước đó", True),
    ("attendance_rate", "Tỷ lệ điểm danh chuyên cần trên lớp (Attendance)", False),
    ("avg_score_norm", "Điểm trung bình kiểm tra & bài tập LMS", False),
    ("submission_rate", "Tỷ lệ nộp bài tập đúng tiến độ", False),
    ("late_submission_rate", "Tỷ lệ nộp bài trễ hạn (Late Submission)", True),
    ("total_clicks_norm", "Mức độ tương tác học liệu VLE (Clicks)", False),
    ("active_days_norm", "Số ngày hoạt động trên VLE (Active Days)", False),
    ("gpa_cumulative_norm", "GPA trung bình tích lũy tất cả các kỳ", False),
    ("gpa_latest_norm", "GPA học kỳ gần nhất", False),
]


def _fmt_sessions(val: float) -> str:
    return f"{int(val)}" if abs(val - round(val)) < 1e-6 else f"{val:.1f}"


class StudentRiskExplainer:
    """
    Explainable AI (XAI) Engine for Heterogeneous Student Risk GNN:
    1. Gradient x Counterfactual Feature Attribution (Attendance with -0.5 late, Multi-Semester + Latest GPA, Exam/LMS)
    2. Relational Subgraph Edge Perturbation + Attendance Exam-Ban Regulation Check
    3. Causal Early Warning Weekly Trajectory Analysis (Sessions / Weeks 1 -> 9)
    """
    def __init__(self, artifact_bundle=None):
        self.artifact_bundle = artifact_bundle or resolve_artifacts()
        self._lock = threading.RLock()
        self.device = torch.device("cpu")
        self.hgt_model = None
        self.temporal_model = None
        self.temperature = 1.0
        self.graph_data = None
        self.weekly_seq = None
        self.student_df = None
        self.safe_mean = None
        self._orig_student_x: Optional[torch.Tensor] = None
        self._student_course: Dict[int, int] = {}
        self._course_assignments: Dict[int, List[int]] = {}
        self._course_lessons: Dict[int, List[int]] = {}
        self._xai_cache: Dict[int, Dict[str, Any]] = {}
        self._live_synced_nodes: set[int] = set()
        self._cached_live_edges: Optional[Dict[Any, torch.Tensor]] = None
        self._edges_dirty: bool = False
        self._load_all()

    def _load_all(self):
        self._xai_cache.clear()
        self._live_synced_nodes.clear()
        self._cached_live_edges = None
        self._edges_dirty = False
        graph_path = self.artifact_bundle.processed / "graph.pt"
        hgt_ckpt_path = self.artifact_bundle.models / "best_hgt_model.pt"
        temp_ckpt_path = self.artifact_bundle.models / "best_temporal_hgt.pt"
        seq_path = self.artifact_bundle.processed / "weekly_sequences.pt"
        csv_path = self.artifact_bundle.processed / "student_features.csv"

        if os.path.exists(csv_path):
            self.student_df = pd.read_csv(csv_path)

        if os.path.exists(graph_path):
            self.graph_data = torch.load(graph_path, map_location=self.device, weights_only=False)
            self._orig_student_x = self.graph_data["student"].x.clone().detach()
            train_safe_mask = (self.graph_data["student"].y == 0) & self.graph_data["student"].train_mask
            if train_safe_mask.sum() == 0:
                train_safe_mask = (self.graph_data["student"].y == 0)
            self.safe_mean = self.graph_data["student"].x[train_safe_mask].mean(dim=0).detach()

            # Pre-index per-course canonical assignments & lessons for inductive live topology reconciliation
            self._student_course.clear()
            self._course_assignments.clear()
            self._course_lessons.clear()
            num_courses = int(self.graph_data["course"].x.size(0)) if "course" in self.graph_data.node_types else 0
            if ("student", "enrolled", "course") in self.graph_data.edge_types:
                ei_enr = self.graph_data[("student", "enrolled", "course")].edge_index
                for s_i, c_i in zip(ei_enr[0].tolist(), ei_enr[1].tolist()):
                    self._student_course[int(s_i)] = int(c_i)

            ei_sub = self.graph_data[("student", "submitted", "assignment")].edge_index if ("student", "submitted", "assignment") in self.graph_data.edge_types else None
            ei_wat = self.graph_data[("student", "watched", "lesson")].edge_index if ("student", "watched", "lesson") in self.graph_data.edge_types else None
            for c_id in range(num_courses):
                s_in_c = [s for s, cid in self._student_course.items() if cid == c_id]
                if not s_in_c:
                    self._course_assignments[c_id] = []
                    self._course_lessons[c_id] = []
                    continue
                s_tensor = torch.tensor(s_in_c, dtype=torch.long, device=self.device)
                if ei_sub is not None:
                    m_sub = torch.isin(ei_sub[0], s_tensor)
                    vals, counts = torch.unique(ei_sub[1, m_sub], return_counts=True)
                    order = torch.argsort(counts, descending=True)
                    self._course_assignments[c_id] = vals[order][:8].tolist()
                else:
                    self._course_assignments[c_id] = []

                if ei_wat is not None:
                    m_wat = torch.isin(ei_wat[0], s_tensor)
                    vals, counts = torch.unique(ei_wat[1, m_wat], return_counts=True)
                    order = torch.argsort(counts, descending=True)
                    self._course_lessons[c_id] = vals[order][:22].tolist()
                else:
                    self._course_lessons[c_id] = []

        if self.graph_data is not None and os.path.exists(hgt_ckpt_path):
            ckpt = torch.load(hgt_ckpt_path, map_location=self.device, weights_only=False)
            validate_loaded_shapes(self.artifact_bundle, self.graph_data, self.student_df,
                                   torch.load(seq_path, map_location="cpu", weights_only=True), ckpt,
                                   torch.load(temp_ckpt_path, map_location="cpu", weights_only=False)
                                   if self.artifact_bundle.temporal_enabled else None)
            self.temperature = max(0.05, float(ckpt.get("temperature", 1.0)))
            self.hgt_model = StudentRiskHGT(
                in_dims=ckpt["in_dims"],
                metadata=self.graph_data.metadata(),
                hidden_channels=ckpt["hidden_channels"],
                num_heads=ckpt["num_heads"],
                num_layers=2,
                dropout=0.0
            ).to(self.device)
            self.hgt_model.load_state_dict(ckpt["model_state_dict"])
            self.hgt_model.eval()

        if os.path.exists(seq_path):
            self.weekly_seq = torch.load(seq_path, map_location=self.device, weights_only=False)

        if self.graph_data is not None and self.weekly_seq is not None and os.path.exists(temp_ckpt_path):
            t_ckpt = torch.load(temp_ckpt_path, map_location=self.device, weights_only=False)
            graph_dims = {node: int(self.graph_data[node].x.shape[1]) for node in self.graph_data.node_types}
            if t_ckpt.get("in_dims") == graph_dims and t_ckpt.get("seq_in_dim", 5) == int(self.weekly_seq.shape[2]):
                self.temporal_model = TemporalHGTModel(
                    in_dims=t_ckpt["in_dims"],
                    metadata=self.graph_data.metadata(),
                    seq_in_dim=t_ckpt.get("seq_in_dim", 5),
                    hidden_channels=t_ckpt["hidden_channels"],
                    num_heads=t_ckpt["num_heads"],
                    dropout=0.0
                ).to(self.device)
                self.temporal_model.load_state_dict(t_ckpt["model_state_dict"])
                self.temporal_model.eval()

    def invalidate_cache(self, student_id: Optional[int] = None):
        if student_id is None:
            self._xai_cache.clear()
        else:
            self._xai_cache.pop(student_id, None)

    def resolve_node_idx(self, student_id: int, allow_dynamic: bool = False) -> int:
        if self.student_df is not None and len(self.student_df) > 0:
            exact = self.student_df[self.student_df["id_student"] == student_id]
            if len(exact) > 0:
                return int(exact.iloc[0]["node_idx"])
            if allow_dynamic:
                return int((student_id - 1) % len(self.student_df))
        raise ValueError(f"Unknown student_id: {student_id}")

    def _sync_live_node_state(
        self,
        node_idx: int,
        total_sessions: int,
        attended_sessions: float,
        assignment_average_score: Optional[float] = None,
        submission_rate: Optional[float] = None,
        late_submission_rate: Optional[float] = None,
        gpa_cumulative: Optional[float] = None,
        gpa_latest: Optional[float] = None,
    ) -> tuple[int, float, float, float]:
        """
        Synchronizes a live portal student's classroom signals onto node_idx while neutralizing
        stale OULAD stranger artifacts (0 VLE clicks, historical failed retakes, failed edges & weak_concepts).
        """
        first_sync = node_idx not in self._live_synced_nodes
        self._live_synced_nodes.add(node_idx)

        total_sessions = max(1, min(9, int(total_sessions)))
        attended_sessions = round(max(0.0, min(float(total_sessions), float(attended_sessions))), 2)
        absent_sessions = round(max(0.0, float(total_sessions) - attended_sessions), 2)
        att_rate = round(attended_sessions / float(total_sessions), 3)

        self.student_df.loc[node_idx, "total_sessions"] = total_sessions
        self.student_df.loc[node_idx, "attended_sessions"] = attended_sessions
        self.student_df.loc[node_idx, "absent_sessions"] = absent_sessions
        self.student_df.loc[node_idx, "attendance_rate"] = att_rate
        self.graph_data["student"].x[node_idx, 2] = float(att_rate)

        # Neutralize OULAD demographic/retake noise on live classroom students
        safe_credits = float(self.safe_mean[0].item()) if self.safe_mean is not None else 0.50
        self.student_df.loc[node_idx, "studied_credits_norm"] = round(safe_credits, 4)
        self.student_df.loc[node_idx, "num_of_prev_attempts"] = 0.0
        self.graph_data["student"].x[node_idx, 0] = safe_credits
        self.graph_data["student"].x[node_idx, 1] = 0.0

        # GPA foundation (update when provided, or neutralize extreme OULAD dropout GPA on first sync)
        if gpa_cumulative is not None and self.graph_data["student"].x.size(1) > 8:
            gc = float(np.clip(gpa_cumulative, 0.0, 4.0))
            self.student_df.loc[node_idx, "gpa_cumulative"] = round(gc, 2)
            self.student_df.loc[node_idx, "gpa_cumulative_norm"] = round(gc / 4.0, 4)
            self.graph_data["student"].x[node_idx, 8] = gc / 4.0
        elif first_sync and self.graph_data["student"].x.size(1) > 8:
            gc = float(self.safe_mean[8].item()) * 4.0 if self.safe_mean is not None else 2.80
            self.student_df.loc[node_idx, "gpa_cumulative"] = round(gc, 2)
            self.student_df.loc[node_idx, "gpa_cumulative_norm"] = round(gc / 4.0, 4)
            self.graph_data["student"].x[node_idx, 8] = gc / 4.0

        if gpa_latest is not None and self.graph_data["student"].x.size(1) > 9:
            gl = float(np.clip(gpa_latest, 0.0, 4.0))
            self.student_df.loc[node_idx, "gpa_latest"] = round(gl, 2)
            self.student_df.loc[node_idx, "gpa_latest_norm"] = round(gl / 4.0, 4)
            self.graph_data["student"].x[node_idx, 9] = gl / 4.0
        elif first_sync and self.graph_data["student"].x.size(1) > 9:
            gl = float(self.student_df.loc[node_idx, "gpa_cumulative"])
            self.student_df.loc[node_idx, "gpa_latest"] = round(gl, 2)
            self.student_df.loc[node_idx, "gpa_latest_norm"] = round(gl / 4.0, 4)
            self.graph_data["student"].x[node_idx, 9] = gl / 4.0

        # Assignment score, submission rate & late rate
        if assignment_average_score is not None:
            score_clamped = float(np.clip(assignment_average_score, 0.0, 100.0))
            self.student_df.loc[node_idx, "avg_score"] = score_clamped
            self.student_df.loc[node_idx, "avg_score_norm"] = score_clamped / 100.0
            self.graph_data["student"].x[node_idx, 3] = score_clamped / 100.0
        elif first_sync:
            default_score = round(float(self.safe_mean[3].item()) * 100.0, 1) if self.safe_mean is not None else 74.0
            self.student_df.loc[node_idx, "avg_score"] = default_score
            self.student_df.loc[node_idx, "avg_score_norm"] = default_score / 100.0
            self.graph_data["student"].x[node_idx, 3] = default_score / 100.0

        if submission_rate is not None:
            sub_clamped = float(np.clip(submission_rate, 0.0, 1.0))
            self.student_df.loc[node_idx, "submission_rate"] = round(sub_clamped, 3)
            self.graph_data["student"].x[node_idx, 4] = sub_clamped
        elif first_sync:
            self.student_df.loc[node_idx, "submission_rate"] = 1.0
            self.graph_data["student"].x[node_idx, 4] = 1.0

        if late_submission_rate is not None:
            late_clamped = float(np.clip(late_submission_rate, 0.0, 1.0))
            self.student_df.loc[node_idx, "late_submission_rate"] = round(late_clamped, 3)
            self.graph_data["student"].x[node_idx, 5] = late_clamped
        elif first_sync:
            self.student_df.loc[node_idx, "late_submission_rate"] = 0.0
            self.graph_data["student"].x[node_idx, 5] = 0.0

        cur_score = float(self.student_df.loc[node_idx, "avg_score"])
        cur_sub = float(self.student_df.loc[node_idx, "submission_rate"])
        cur_late = float(self.student_df.loc[node_idx, "late_submission_rate"])

        # Align unobserved VLE engagement proxies with live classroom attendance & submission progress
        engagement = float(np.clip(0.50 * att_rate + 0.35 * cur_sub + 0.15 * (cur_score / 100.0), 0.12, 1.0))
        safe_clicks = float(self.safe_mean[6].item()) if (self.safe_mean is not None and len(self.safe_mean) > 6) else 0.72
        safe_days = float(self.safe_mean[7].item()) if (self.safe_mean is not None and len(self.safe_mean) > 7) else 0.68
        clicks_norm = float(np.clip(safe_clicks * (0.45 + 0.65 * engagement), 0.10, 1.0))
        days_norm = float(np.clip(safe_days * (0.45 + 0.65 * engagement), 0.10, 1.0))
        self.graph_data["student"].x[node_idx, 6] = clicks_norm
        self.student_df.loc[node_idx, "total_clicks"] = int(round(clicks_norm * 100.0))
        self.student_df.loc[node_idx, "total_clicks_norm"] = round(clicks_norm, 4)
        if self.graph_data["student"].x.size(1) > 7:
            self.graph_data["student"].x[node_idx, 7] = days_norm
            self.student_df.loc[node_idx, "active_days"] = max(1, int(round(days_norm * 16.0)))

        # Synchronize assignment edge attributes for this student node
        if ("student", "submitted", "assignment") in self.graph_data.edge_types:
            store = self.graph_data[("student", "submitted", "assignment")]
            ei_s = store.edge_index
            if hasattr(store, "edge_attr") and store.edge_attr is not None:
                mask_s = (ei_s[0] == node_idx)
                if mask_s.any():
                    store.edge_attr[mask_s, 0] = float(cur_score / 100.0)
                    if store.edge_attr.size(1) > 1:
                        store.edge_attr[mask_s, 1] = float(cur_late)

        # Recompute weak_concepts solely from actual live deficits (never leak OULAD stranger's weak topics)
        live_weak: List[str] = []
        if cur_score < 55.0 or cur_sub < 0.75:
            live_weak.append(CONCEPTS[0])
        if att_rate < 0.80 or absent_sessions >= 1.5 or (cur_score < 62.0 and cur_sub < 0.90):
            live_weak.append(CONCEPTS[1])
        self.student_df.loc[node_idx, "weak_concepts"] = "|".join(live_weak)
        self._edges_dirty = True

        return total_sessions, attended_sessions, absent_sessions, att_rate

    def _reconcile_topology_for_nodes(
        self,
        base_edge_dict: Dict[Any, torch.Tensor],
        node_specs: List[tuple[int, float, float, float, torch.Tensor]],
    ) -> Dict[Any, torch.Tensor]:
        """
        Inductively reconciles heterogeneous edges (watched, submitted, passed, failed, peer_similar)
        for live/hypothetical student nodes so HGT message passing reflects their true classroom behavior
        instead of a collided OULAD dropout node's empty neighborhood.
        """
        if not node_specs:
            return base_edge_dict

        mod_edges = dict(base_edge_dict)
        node_ids = [s[0] for s in node_specs]
        node_tensor = torch.tensor(node_ids, dtype=torch.long, device=self.device)

        wat_src, wat_dst = [], []
        sub_src, sub_dst = [], []
        pas_src, pas_dst = [], []
        fai_src, fai_dst = [], []
        peer_src, peer_dst = [], []

        ref_x = self._orig_student_x if self._orig_student_x is not None else self.graph_data["student"].x
        query_mat = torch.stack([s[4] for s in node_specs], dim=0)
        dist_mat = torch.cdist(query_mat, ref_x, p=2)
        for row_i, n_idx in enumerate(node_ids):
            dist_mat[row_i, n_idx] = 1e9
        knn_indices = torch.topk(dist_mat, k=min(4, ref_x.size(0) - 1), dim=1, largest=False).indices

        for row_i, (n_idx, att_r, avg_score, sub_r, _) in enumerate(node_specs):
            c_id = self._student_course.get(n_idx, 0)
            c_ass = self._course_assignments.get(c_id, [])
            c_les = self._course_lessons.get(c_id, [])

            eng = float(np.clip(0.50 * att_r + 0.35 * sub_r + 0.15 * (avg_score / 100.0), 0.05, 1.0))
            n_wat = int(round(eng * len(c_les)))
            n_sub = int(round(sub_r * len(c_ass)))
            n_pass = int(round(np.clip((avg_score - 40.0) / 35.0, 0.0, 1.0) * n_sub)) if avg_score >= 50.0 else 0

            for l_id in c_les[:n_wat]:
                wat_src.append(n_idx)
                wat_dst.append(l_id)
            for a_id in c_ass[:n_sub]:
                sub_src.append(n_idx)
                sub_dst.append(a_id)
            for a_id in c_ass[:n_pass]:
                pas_src.append(n_idx)
                pas_dst.append(a_id)
            if avg_score < 60.0 or sub_r < 0.85:
                for a_id in c_ass[n_pass:]:
                    fai_src.append(n_idx)
                    fai_dst.append(a_id)

            peers = knn_indices[row_i].tolist()
            for p_id in peers:
                peer_src.extend([n_idx, p_id])
                peer_dst.extend([p_id, n_idx])

        def update_bipartite(et_fwd, et_rev, add_s, add_d):
            if et_fwd not in mod_edges:
                return
            ei = mod_edges[et_fwd]
            base = ei[:, ~torch.isin(ei[0], node_tensor)]
            if add_s:
                extra = torch.tensor([add_s, add_d], dtype=torch.long, device=self.device)
                merged = torch.cat([base, extra], dim=1)
            else:
                merged = base
            mod_edges[et_fwd] = merged
            if et_rev in mod_edges:
                mod_edges[et_rev] = torch.stack([merged[1], merged[0]], dim=0)

        update_bipartite(("student", "watched", "lesson"), ("lesson", "rev_watched", "student"), wat_src, wat_dst)
        update_bipartite(("student", "submitted", "assignment"), ("assignment", "rev_submitted", "student"), sub_src, sub_dst)
        update_bipartite(("student", "passed", "assignment"), ("assignment", "rev_passed", "student"), pas_src, pas_dst)
        update_bipartite(("student", "failed", "assignment"), ("assignment", "rev_failed", "student"), fai_src, fai_dst)

        if ("student", "peer_similar", "student") in mod_edges:
            ei_p = mod_edges[("student", "peer_similar", "student")]
            keep_p = (~torch.isin(ei_p[0], node_tensor)) & (~torch.isin(ei_p[1], node_tensor))
            base_p = ei_p[:, keep_p]
            if peer_src:
                extra_p = torch.tensor([peer_src, peer_dst], dtype=torch.long, device=self.device)
                merged_p = torch.cat([base_p, extra_p], dim=1)
            else:
                merged_p = base_p
            mod_edges[("student", "peer_similar", "student")] = merged_p
            if ("student", "rev_peer_similar", "student") in mod_edges:
                mod_edges[("student", "rev_peer_similar", "student")] = torch.stack([merged_p[1], merged_p[0]], dim=0)

        return mod_edges

    def _effective_edge_dict(self) -> Dict[Any, torch.Tensor]:
        edge_dict = self.graph_data.edge_index_dict
        if not self._live_synced_nodes or self.student_df is None:
            return edge_dict
        if not self._edges_dirty and self._cached_live_edges is not None:
            return self._cached_live_edges

        specs: List[tuple[int, float, float, float, torch.Tensor]] = []
        for n_idx in sorted(self._live_synced_nodes):
            row = self.student_df.iloc[n_idx]
            specs.append((
                n_idx,
                float(row.get("attendance_rate", 1.0)),
                float(row.get("avg_score", 72.0)),
                float(row.get("submission_rate", 1.0)),
                self.graph_data["student"].x[n_idx].detach(),
            ))
        self._cached_live_edges = self._reconcile_topology_for_nodes(edge_dict, specs)
        self._edges_dirty = False
        return self._cached_live_edges

    def update_attendance_in_memory(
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
    ):
        """
        Updates the live graph tensor and dataframe for a student's weekly attendance (1.0 present, 0.5 late, 0.0 absent),
        exam/LMS grades (missed = 0), submission/late rates, and cumulative + latest GPA, then invalidates cache.
        """
        if self.graph_data is None or self.student_df is None:
            self._load_all()

        with self._lock:
            node_idx = self.resolve_node_idx(student_id, allow_dynamic=allow_dynamic)
            self._sync_live_node_state(
                node_idx=node_idx,
                total_sessions=total_sessions,
                attended_sessions=attended_sessions,
                assignment_average_score=assignment_average_score,
                submission_rate=submission_rate,
                late_submission_rate=late_submission_rate,
                gpa_cumulative=gpa_cumulative,
                gpa_latest=gpa_latest,
            )
            self.invalidate_cache(student_id)

    def explain_student(
        self,
        student_id: int,
        force_refresh: bool = False,
        allow_dynamic: bool = False,
        include_trajectory: bool = True,
        fast_bulk: bool = False,
    ) -> Dict[str, Any]:
        with self._lock:
            return self._explain_student_locked(student_id, force_refresh, allow_dynamic, include_trajectory, fast_bulk)

    def _explain_student_locked(
        self,
        student_id: int,
        force_refresh: bool = False,
        allow_dynamic: bool = False,
        include_trajectory: bool = True,
        fast_bulk: bool = False,
    ) -> Dict[str, Any]:
        if self.hgt_model is None or self.graph_data is None:
            self._load_all()

        if not force_refresh and include_trajectory and not fast_bulk and student_id in self._xai_cache:
            return self._xai_cache[student_id]

        node_idx = self.resolve_node_idx(student_id, allow_dynamic=allow_dynamic)
        row = self.student_df.iloc[node_idx]
        eff_edges = self._effective_edge_dict()

        # Fast bulk path (< 3ms per student): single no-grad HGT forward pass without counterfactual edge loops
        if fast_bulk:
            with torch.no_grad():
                logits = self.hgt_model(self.graph_data.x_dict, eff_edges) / self.temperature
                base_hgt_prob = float(torch.softmax(logits[node_idx], dim=-1)[1].item())
            raw_attr = np.zeros(int(self.graph_data["student"].x.size(1)), dtype=np.float32)
        else:
            # 1. Gradient x Counterfactual Feature Attributions
            with torch.enable_grad():
                x_dict = {nt: self.graph_data[nt].x.clone().detach() for nt in self.graph_data.node_types}
                x_dict["student"].requires_grad_(True)

                logits = self.hgt_model(x_dict, eff_edges) / self.temperature
                probs = torch.softmax(logits[node_idx], dim=-1)
                base_hgt_prob = float(probs[1].item())

                target_margin = logits[node_idx, 1] - logits[node_idx, 0]
                self.hgt_model.zero_grad()
                target_margin.backward()

                grad = x_dict["student"].grad[node_idx].detach()
            diff_from_safe = (self.graph_data["student"].x[node_idx] - self.safe_mean).detach()
            raw_attr = (grad * diff_from_safe).numpy()

        # Real-time weekly calibration across sessions 1..9 (including -0.5 late, missed=0 exam/LMS, and multi-GPA)
        att_rate = float(row.get("attendance_rate", 0.889))
        total_sessions = int(row.get("total_sessions", 9))
        attended_sessions = float(row.get("attended_sessions", max(0.0, total_sessions - 1)))
        absent_sessions = round(max(0.0, float(total_sessions) - attended_sessions), 2)
        avg_score = float(row.get("avg_score", 70.0))
        gpa_cum = float(row.get("gpa_cumulative", 2.6))
        gpa_lat = float(row.get("gpa_latest", gpa_cum))

        # Regulation check: >= 2.0 missed points out of 9 sessions permanently violates 80% attendance;
        # in early sessions (e.g. session 1..3), 1.0 or 1.5 missed points already triggers immediate early warning!
        guaranteed_exam_ban = cannot_reach_attendance_threshold(attended_sessions, total_sessions)
        early_att_warning = (not guaranteed_exam_ban) and (absent_sessions >= 1.0 or att_rate < 0.80)

        att_delta = (0.85 - att_rate) * 0.42
        if guaranteed_exam_ban:
            att_delta += 0.18
        elif early_att_warning:
            att_delta += 0.08

        gpa_drop = max(0.0, gpa_cum - gpa_lat)
        gpa_delta = max(0.0, (2.25 - gpa_lat) * 0.10) + max(0.0, (2.25 - gpa_cum) * 0.08) + gpa_drop * 0.08
        score_delta = max(0.0, (50.0 - avg_score) / 100.0 * 0.18) - max(0.0, (avg_score - 78.0) / 100.0 * 0.08)

        # In early weeks (1..3), scale GNN prior slightly toward observed live signals so good students aren't over-penalized
        # while students who skip session 1 / fail early quiz / have low GPA are flagged immediately!
        session_progress = min(1.0, total_sessions / 5.0)
        live_anchor = float(np.clip(
            0.22 + max(0.0, 0.88 - att_rate) * 0.55 + max(0.0, (60.0 - avg_score) / 100.0) * 0.45
            + max(0.0, (2.5 - 0.5 * (gpa_cum + gpa_lat)) * 0.18),
            0.05, 0.96
        ))
        blended_base = session_progress * base_hgt_prob + (1.0 - session_progress) * (0.55 * base_hgt_prob + 0.45 * live_anchor)
        risk_prob = float(np.clip(blended_base + att_delta + gpa_delta + score_delta, 0.02, 0.99))

        # Ensure attendance & GPA attributions reflect live deficits
        safe_att = float(self.safe_mean[2].item())
        if abs(raw_attr[2]) < 0.05 and abs(att_rate - safe_att) > 0.02:
            raw_attr[2] = (safe_att - att_rate) * 1.5
        if len(raw_attr) > 8 and abs(raw_attr[8]) < 0.03:
            raw_attr[8] = (float(self.safe_mean[8].item()) - (gpa_cum / 4.0)) * 0.9
        if len(raw_attr) > 9 and abs(raw_attr[9]) < 0.03:
            raw_attr[9] = (float(self.safe_mean[9].item()) - (gpa_lat / 4.0)) * 1.1

        max_abs = max(1e-4, float(np.max(np.abs(raw_attr))))
        norm_attr = raw_attr / max_abs

        feature_attributions = []
        num_feats = min(len(FEATURE_METADATA), int(self.graph_data["student"].x.size(1)))
        for i, (col_name, label_vi, _) in enumerate(FEATURE_METADATA[:num_feats]):
            impact = float(norm_attr[i])
            val = float(self.graph_data["student"].x[node_idx, i].item())
            safe_val = float(self.safe_mean[i].item())

            if col_name == "attendance_rate":
                exam_ban_note = " - CẢNH BÁO CẤM THI (>20% vắng)" if att_rate < 0.80 else ""
                desc = (
                    f"Điểm chuyên cần: {_fmt_sessions(attended_sessions)}/{total_sessions} buổi "
                    f"({att_rate*100:.0f}%, mất {_fmt_sessions(absent_sessions)} buổi{exam_ban_note} | "
                    f"Chuẩn an toàn: {safe_val*100:.0f}%)"
                )
            elif col_name == "avg_score_norm":
                desc = f"Điểm TB kiểm tra & LMS: {avg_score / 10.0:.1f}/10 (Chuẩn nhóm an toàn: {safe_val * 10:.1f}/10)"
            elif col_name == "submission_rate":
                desc = f"Tỷ lệ làm bài: {row['submission_rate']*100:.0f}% (Chuẩn nhóm an toàn: {safe_val*100:.0f}%)"
            elif col_name == "late_submission_rate":
                desc = f"Tỷ lệ nộp trễ: {row['late_submission_rate']*100:.0f}% (Chuẩn nhóm an toàn: {safe_val*100:.0f}%)"
            elif col_name == "total_clicks_norm":
                desc = f"Tương tác học liệu VLE: {int(row['total_clicks'])} clicks (Chuẩn an toàn: ~{int(safe_val*100)} clicks)"
            elif col_name == "num_of_prev_attempts":
                desc = f"Số lần học lại trước đó: {int(row['num_of_prev_attempts'])} lần"
            elif col_name == "active_days_norm":
                act_days = int(row.get("active_days", 0))
                desc = f"Số ngày hoạt động trên VLE: {act_days} ngày (Chuẩn nhóm an toàn: {safe_val*100:.0f}% mức trần P98)"
            elif col_name == "gpa_cumulative_norm":
                desc = f"GPA trung bình cộng các kỳ trước: {gpa_cum:.2f}/4.00 (Chuẩn an toàn: {safe_val*4.0:.2f}/4.00)"
            elif col_name == "gpa_latest_norm":
                trend_note = f" · giảm {gpa_drop:.2f} so với TB tích lũy" if gpa_drop >= 0.25 else ""
                desc = f"GPA học kỳ gần nhất: {gpa_lat:.2f}/4.00{trend_note} (Chuẩn an toàn: {safe_val*4.0:.2f}/4.00)"
            else:
                desc = f"Số tín chỉ đăng ký: {int(round(val*120))} tín chỉ"

            feature_attributions.append({
                "feature_key": col_name,
                "feature_name": label_vi,
                "description": desc,
                "impact_score": round(impact, 3),
                "is_negative_impact": bool(impact > 0.0)
            })

        feature_attributions.sort(key=lambda x: abs(x["impact_score"]), reverse=True)

        # 2. Subgraph Edge Perturbation (skip expensive edge perturbation loop in fast_bulk mode)
        subgraph_edges = [] if fast_bulk else self._explain_subgraph_edges(node_idx, risk_prob, attended_sessions, total_sessions, absent_sessions)

        # 3. Causal Early Warning Weekly Trajectory (Sessions 1 -> 9)
        trajectory = self._compute_weekly_trajectory(node_idx) if (include_trajectory and not fast_bulk) else []

        result = {
            "student_id": student_id,
            "graph_node_idx": int(node_idx),
            "risk_score": round(risk_prob, 4),
            "risk_score_kind": "composite_warning_score_not_calibrated_probability",
            "model_validation_status": self.artifact_bundle.model_validation_status,
            "trajectory_kind": "learned_temporal_prediction" if trajectory else "unavailable",
            "risk_level": "High" if risk_prob >= 0.70 else ("Medium" if risk_prob >= 0.40 else "Low"),
            "attendance_rate": round(att_rate, 3),
            "attended_sessions": round(attended_sessions, 2),
            "total_sessions": total_sessions,
            "absent_sessions": round(absent_sessions, 2),
            "gpa_cumulative": round(gpa_cum, 2),
            "gpa_latest": round(gpa_lat, 2),
            "feature_attributions": [] if fast_bulk else feature_attributions,
            "subgraph_explanations": subgraph_edges,
            "early_warning_trajectory": trajectory,
            "ego_graph": None if fast_bulk else self._build_ego_graph_unlocked(
                student_id=student_id,
                node_idx=node_idx,
                row=row,
                risk_prob=risk_prob,
                attended_sessions=attended_sessions,
                total_sessions=total_sessions,
                absent_sessions=absent_sessions,
                gpa_cum=gpa_cum,
                gpa_lat=gpa_lat,
                subgraph_edges=subgraph_edges,
                include_peers=True,
            ),
        }
        if include_trajectory and not fast_bulk:
            self._xai_cache[student_id] = result
        return result

    def build_ego_graph(
        self,
        student_id: int,
        allow_dynamic: bool = False,
        include_peers: bool = True,
    ) -> Dict[str, Any]:
        with self._lock:
            if self.hgt_model is None or self.graph_data is None:
                self._load_all()
            xai = self._explain_student_locked(
                student_id,
                force_refresh=False,
                allow_dynamic=allow_dynamic,
                include_trajectory=False,
                fast_bulk=False,
            )
            node_idx = xai["graph_node_idx"]
            row = self.student_df.iloc[node_idx]
            return self._build_ego_graph_unlocked(
                student_id=student_id,
                node_idx=node_idx,
                row=row,
                risk_prob=float(xai["risk_score"]),
                attended_sessions=float(xai["attended_sessions"]),
                total_sessions=int(xai["total_sessions"]),
                absent_sessions=float(xai["absent_sessions"]),
                gpa_cum=float(xai["gpa_cumulative"]),
                gpa_lat=float(xai["gpa_latest"]),
                subgraph_edges=xai.get("subgraph_explanations", []),
                include_peers=include_peers,
            )

    @torch.no_grad()
    def _build_ego_graph_unlocked(
        self,
        student_id: int,
        node_idx: int,
        row: pd.Series,
        risk_prob: float,
        attended_sessions: float,
        total_sessions: int,
        absent_sessions: float,
        gpa_cum: float,
        gpa_lat: float,
        subgraph_edges: List[Dict[str, Any]],
        include_peers: bool = True,
    ) -> Dict[str, Any]:
        edge_dict = self._effective_edge_dict()
        nodes: List[Dict[str, Any]] = []
        edges: List[Dict[str, Any]] = []
        seen_nodes = set()

        def add_node(node_id: str, node_type: str, label: str, ring: int, status: str, subtitle: str = "", detail: str = "", score: Optional[float] = None):
            if node_id in seen_nodes:
                return
            seen_nodes.add(node_id)
            nodes.append({
                "id": node_id,
                "node_type": node_type,
                "label": label,
                "ring": ring,
                "status": status,
                "subtitle": subtitle,
                "detail": detail,
                "score": round(score, 4) if score is not None else None,
            })

        def add_edge(source: str, target: str, relation: str, label: str, status: str, weight: float, explanation: str):
            edges.append({
                "id": f"{source}__{relation}__{target}",
                "source": source,
                "target": target,
                "relation": relation,
                "label": label,
                "status": status,
                "weight": round(float(np.clip(weight, 0.05, 1.0)), 4),
                "explanation": explanation,
            })

        # 0. Center Student Node
        student_nid = f"student_{student_id}"
        st_status = "danger" if risk_prob >= 0.70 else ("warning" if risk_prob >= 0.40 else "safe")
        add_node(
            student_nid,
            "student",
            f"SV #{student_id}",
            ring=0,
            status=st_status,
            subtitle=f"Nguy cơ {risk_prob*100:.0f}%",
            detail=f"Nút trung tâm sinh viên #{student_id} (Graph Node #{node_idx}) · Xác suất nguy cơ dự báo: {risk_prob*100:.1f}%",
            score=risk_prob,
        )

        # 1. Course Node (1-hop enrolled)
        code_mod = str(row.get("code_module", "CNTT"))
        course_idx = 0
        if ("student", "enrolled", "course") in edge_dict:
            ei_enr = edge_dict[("student", "enrolled", "course")]
            m_enr = (ei_enr[0] == node_idx)
            if m_enr.any():
                course_idx = int(ei_enr[1][m_enr][0].item())
        course_nid = f"course_{course_idx}"
        add_node(
            course_nid,
            "course",
            f"Học phần {code_mod}",
            ring=1,
            status="neutral",
            subtitle="9 buổi · 45 tiết",
            detail=f"Học phần {code_mod} · Quy định chuyên cần tối thiểu 80% (≥ 8/9 buổi) để dự thi cuối kỳ.",
        )
        add_edge(
            student_nid,
            course_nid,
            "enrolled",
            "đăng ký học",
            "neutral",
            0.30,
            f"Cạnh ('student', 'enrolled', 'course'): Sinh viên đăng ký học phần {code_mod}.",
        )

        # 2. Attendance Regulation Node (1-hop)
        att_rate = attended_sessions / float(max(1, total_sessions))
        att_status = "danger" if att_rate < 0.80 else ("warning" if absent_sessions >= 0.5 else "safe")
        att_contrib = max(0.18, (0.88 - att_rate) * 0.65) if att_rate < 0.80 else (0.12 if absent_sessions >= 0.5 else 0.22)
        att_nid = "attendance_reg"
        add_node(
            att_nid,
            "attendance",
            f"Chuyên cần {_fmt_sessions(attended_sessions)}/{total_sessions}",
            ring=1,
            status=att_status,
            subtitle=f"{att_rate*100:.0f}% ({'Nguy cơ cấm thi' if att_rate < 0.80 else 'Đủ điều kiện'})",
            detail=f"Có mặt {_fmt_sessions(attended_sessions)}/{total_sessions} buổi, mất {_fmt_sessions(absent_sessions)} buổi (ngưỡng dự thi 80%).",
            score=att_rate,
        )
        add_edge(
            student_nid,
            att_nid,
            "attended_class",
            f"{att_rate*100:.0f}% chuyên cần",
            att_status,
            att_contrib,
            f"Tín hiệu chuyên cần lớp học: đạt {_fmt_sessions(attended_sessions)}/{total_sessions} buổi ({att_rate*100:.0f}%).",
        )

        # 3. Multi-Semester GPA Foundation Node (1-hop)
        gpa_drop = max(0.0, gpa_cum - gpa_lat)
        gpa_status = "danger" if (gpa_lat < 2.0 or gpa_cum < 2.0) else ("warning" if (gpa_lat < 2.4 or gpa_drop >= 0.35) else "safe")
        gpa_nid = "gpa_foundation"
        add_node(
            gpa_nid,
            "gpa",
            f"GPA {gpa_lat:.2f}/4.0",
            ring=1,
            status=gpa_status,
            subtitle=f"TB tích lũy {gpa_cum:.2f}",
            detail=f"GPA trung bình các kỳ: {gpa_cum:.2f}/4.00 · GPA học kỳ gần nhất: {gpa_lat:.2f}/4.00.",
            score=gpa_lat / 4.0,
        )
        add_edge(
            student_nid,
            gpa_nid,
            "academic_history",
            f"GPA kỳ gần nhất {gpa_lat:.2f}",
            gpa_status,
            0.45 if gpa_status == "danger" else (0.28 if gpa_status == "warning" else 0.20),
            f"Nền tảng học lực đa kỳ: TB {gpa_cum:.2f}/4.00, kỳ gần nhất {gpa_lat:.2f}/4.00.",
        )

        # 4. Assignment Nodes (1-hop submitted / failed / passed) + 2-hop Concept Nodes
        ass_to_concept_idx: Dict[int, int] = {}
        if ("assignment", "tests", "concept") in edge_dict:
            ei_tc = edge_dict[("assignment", "tests", "concept")]
            for a_i, c_i in zip(ei_tc[0].tolist(), ei_tc[1].tolist()):
                ass_to_concept_idx[int(a_i)] = int(c_i) % len(CONCEPTS)

        perturbation_by_ass: Dict[str, float] = {}
        for sub_e in subgraph_edges:
            a_lbl = str(sub_e.get("assignment_node", ""))
            if a_lbl.startswith("Assignment #"):
                perturbation_by_ass[a_lbl] = float(sub_e.get("risk_contribution", 0.15))

        failed_set = set()
        if ("student", "failed", "assignment") in edge_dict:
            ei_f = edge_dict[("student", "failed", "assignment")]
            failed_set = set(ei_f[1][ei_f[0] == node_idx].tolist())

        sub_items: List[tuple] = []
        if ("student", "submitted", "assignment") in edge_dict:
            ei_s = edge_dict[("student", "submitted", "assignment")]
            ea_s = self.graph_data[("student", "submitted", "assignment")].edge_attr
            use_live_attr = (node_idx in self._live_synced_nodes) or (ea_s is None) or (ea_s.size(0) != ei_s.size(1))
            live_sc = float(row.get("avg_score", 70.0)) / 100.0
            live_late = float(row.get("late_submission_rate", 0.0)) > 0.25
            mask_s = (ei_s[0] == node_idx)
            idxs = torch.where(mask_s)[0].tolist()
            for e_pos in idxs:
                a_idx = int(ei_s[1, e_pos].item())
                sc_norm = live_sc if use_live_attr else (float(ea_s[e_pos, 0].item()) if ea_s.size(1) > 0 else 0.6)
                is_late = live_late if use_live_attr else (bool(ea_s[e_pos, 1].item() > 0.5) if ea_s.size(1) > 1 else False)
                is_fail = (a_idx in failed_set) or sc_norm < 0.55 or is_late
                sub_items.append((0 if is_fail else 1, sc_norm, a_idx, is_late, is_fail))

        sub_items.sort(key=lambda t: (t[0], t[1]))
        selected_assignments = sub_items[:5]

        weak_raw = str(row.get("weak_concepts", ""))
        weak_set = {w.strip() for w in weak_raw.split("|") if w.strip() and w.strip() != "nan"}
        linked_concepts = set()

        for _, sc_norm, a_idx, is_late, is_fail in selected_assignments:
            a_nid = f"assignment_{a_idx}"
            score_10 = round(sc_norm * 10.0, 1)
            a_status = "danger" if sc_norm < 0.50 else ("warning" if is_late or is_fail else "safe")
            late_tag = " · Nộp trễ" if is_late else ""
            a_key = f"Assignment #{a_idx + 1}"
            contrib = perturbation_by_ass.get(a_key, 0.38 if a_status == "danger" else (0.24 if a_status == "warning" else 0.16))

            add_node(
                a_nid,
                "assignment",
                f"Bài KT/BT #{a_idx + 1}",
                ring=1,
                status=a_status,
                subtitle=f"{score_10:.1f}/10{late_tag}",
                detail=f"Bài kiểm tra / Bài tập #{a_idx + 1}: đạt {score_10:.1f}/10{late_tag} · Mức đóng góp cạnh GNN: {contrib:.2f}.",
                score=sc_norm,
            )
            rel_name = "failed" if is_fail else "passed"
            add_edge(
                student_nid,
                a_nid,
                rel_name,
                f"{score_10:.1f}/10{late_tag}",
                a_status,
                contrib,
                f"Cạnh ('student', '{rel_name}', 'assignment'): Bài #{a_idx + 1} đạt {score_10:.1f}/10{late_tag}.",
            )

            c_idx = ass_to_concept_idx.get(a_idx, a_idx % len(CONCEPTS))
            c_full = CONCEPTS[c_idx]
            c_short = c_full.split("(")[0].strip()
            c_nid = f"concept_{c_idx}"
            c_is_weak = (c_full in weak_set) or is_fail
            linked_concepts.add(c_idx)
            add_node(
                c_nid,
                "concept",
                c_short,
                ring=2,
                status="danger" if (c_full in weak_set and risk_prob >= 0.40) else ("warning" if c_is_weak else "safe"),
                subtitle="Chủ đề cần củng cố" if c_is_weak else "Chủ đề nắm vững",
                detail=f"Khái niệm kiến thức (2-hop Concept Node): {c_full}.",
            )
            add_edge(
                a_nid,
                c_nid,
                "tests",
                "kiểm tra kiến thức",
                "warning" if c_is_weak else "neutral",
                0.26 if c_is_weak else 0.14,
                f"Cạnh lan truyền bậc 2 ('assignment', 'tests', 'concept'): Bài #{a_idx + 1} đánh giá chủ đề '{c_full}'.",
            )

        # Ensure any flagged weak_concepts appear even if student had 0 submissions!
        for c_idx, c_full in enumerate(CONCEPTS):
            if c_full in weak_set and c_idx not in linked_concepts:
                c_nid = f"concept_{c_idx}"
                c_short = c_full.split("(")[0].strip()
                add_node(
                    c_nid,
                    "concept",
                    c_short,
                    ring=2,
                    status="danger",
                    subtitle="Chủ đề thiếu bài/vắng buổi",
                    detail=f"Chủ đề kiến thức bị ảnh hưởng do vắng buổi học hoặc chưa nộp bài tập: {c_full}.",
                )
                add_edge(
                    att_nid,
                    c_nid,
                    "missed_topic",
                    "thiếu hụt kiến thức",
                    "danger",
                    0.32,
                    f"Vắng buổi học hoặc thiếu bài tập dẫn tới hổng kiến thức chủ đề '{c_full}'.",
                )

        # 5. Peer Cohort Context Nodes (2-hop through Course hub, hidden in Student view for privacy)
        if include_peers and ("student", "enrolled", "course") in edge_dict:
            ei_enr = edge_dict[("student", "enrolled", "course")]
            same_course_peers = [
                int(s_i) for s_i in ei_enr[0][ei_enr[1] == course_idx].tolist()
                if int(s_i) != node_idx
            ]
            # Pick 1 safe benchmark peer and 1 similar-risk peer for contrastive graph context
            chosen_peers = []
            for p_idx in same_course_peers:
                p_row = self.student_df.iloc[p_idx]
                if int(p_row.get("is_at_risk", 0)) == 0:
                    chosen_peers.append((p_idx, p_row, "Nhóm chuẩn an toàn"))
                    break
            for p_idx in same_course_peers:
                if any(p_idx == x[0] for x in chosen_peers):
                    continue
                p_row = self.student_df.iloc[p_idx]
                if int(p_row.get("is_at_risk", 0)) == (1 if risk_prob >= 0.5 else 0):
                    chosen_peers.append((p_idx, p_row, "Đồng môn cùng xu hướng"))
                    break

            for rank, (p_idx, p_row, peer_tag) in enumerate(chosen_peers[:2], start=1):
                p_nid = f"peer_{p_idx}"
                p_att = float(p_row.get("attendance_rate", 0.9)) * 100
                p_gpa = float(p_row.get("gpa_latest", 2.8))
                p_risk = int(p_row.get("is_at_risk", 0))
                p_status = "danger" if p_risk == 1 else "safe"
                add_node(
                    p_nid,
                    "peer",
                    f"Đồng môn #{rank}",
                    ring=2,
                    status=p_status,
                    subtitle=peer_tag,
                    detail=f"Nút sinh viên ẩn danh cùng học phần ({peer_tag}) · Chuyên cần {p_att:.0f}%, GPA {p_gpa:.2f}/4.0 — truyền thông điệp qua nút Học phần trong HGT.",
                )
                add_edge(
                    course_nid,
                    p_nid,
                    "co_enrolled",
                    "cùng học phần",
                    "neutral",
                    0.15,
                    f"Cạnh đồng môn qua nút Học phần giúp HGT hiệu chuẩn mặt bằng chung của lớp.",
                )

        high_risk_edges = sum(1 for e in edges if e["status"] in ("danger", "warning"))
        return {
            "center_node_id": student_nid,
            "nodes": nodes,
            "edges": edges,
            "summary": {
                "total_nodes": len(nodes),
                "total_edges": len(edges),
                "risk_edges": high_risk_edges,
                "includes_peers": include_peers,
            },
        }

    def _score_hypothetical_unlocked(
        self,
        node_idx: int,
        attended_sessions: float,
        total_sessions: int,
        avg_score: float,
        submission_rate: float,
        late_submission_rate: float,
        gpa_cum: float,
        gpa_lat: float,
    ) -> Dict[str, Any]:
        total_sessions = max(1, min(9, int(total_sessions)))
        attended_sessions = float(np.clip(attended_sessions, 0.0, float(total_sessions)))
        absent_sessions = round(max(0.0, float(total_sessions) - attended_sessions), 2)
        att_rate = attended_sessions / float(total_sessions)
        avg_score = float(np.clip(avg_score, 0.0, 100.0))
        submission_rate = float(np.clip(submission_rate, 0.0, 1.0))
        late_submission_rate = float(np.clip(late_submission_rate, 0.0, 1.0))
        gpa_cum = float(np.clip(gpa_cum, 0.0, 4.0))
        gpa_lat = float(np.clip(gpa_lat, 0.0, 4.0))

        # Clone ONLY student feature matrix so live graph state is never mutated
        x_sim = {
            nt: (self.graph_data[nt].x.clone() if nt == "student" else self.graph_data[nt].x)
            for nt in self.graph_data.node_types
        }
        x_sim["student"][node_idx, 2] = float(att_rate)
        x_sim["student"][node_idx, 3] = avg_score / 100.0
        x_sim["student"][node_idx, 4] = submission_rate
        x_sim["student"][node_idx, 5] = late_submission_rate
        if node_idx in self._live_synced_nodes:
            eng = float(np.clip(0.50 * att_rate + 0.35 * submission_rate + 0.15 * (avg_score / 100.0), 0.12, 1.0))
            safe_clicks = float(self.safe_mean[6].item()) if (self.safe_mean is not None and len(self.safe_mean) > 6) else 0.72
            safe_days = float(self.safe_mean[7].item()) if (self.safe_mean is not None and len(self.safe_mean) > 7) else 0.68
            x_sim["student"][node_idx, 6] = float(np.clip(safe_clicks * (0.45 + 0.65 * eng), 0.10, 1.0))
            if x_sim["student"].size(1) > 7:
                x_sim["student"][node_idx, 7] = float(np.clip(safe_days * (0.45 + 0.65 * eng), 0.10, 1.0))
        if x_sim["student"].size(1) > 8:
            x_sim["student"][node_idx, 8] = gpa_cum / 4.0
        if x_sim["student"].size(1) > 9:
            x_sim["student"][node_idx, 9] = gpa_lat / 4.0

        # Counterfactual edge adjustment: reconcile hypothetical student neighborhood without mutating live graph
        base_edges = self._effective_edge_dict()
        mod_edges = self._reconcile_topology_for_nodes(
            base_edges,
            [(node_idx, float(att_rate), float(avg_score), float(submission_rate), x_sim["student"][node_idx].detach())],
        )

        logits = self.hgt_model(x_sim, mod_edges) / self.temperature
        base_hgt_prob = float(torch.softmax(logits[node_idx], dim=-1)[1].item())

        guaranteed_exam_ban = cannot_reach_attendance_threshold(attended_sessions, total_sessions)
        early_att_warning = (not guaranteed_exam_ban) and (absent_sessions >= 1.0 or att_rate < 0.80)

        att_delta = (0.85 - att_rate) * 0.42
        if guaranteed_exam_ban:
            att_delta += 0.18
        elif early_att_warning:
            att_delta += 0.08

        gpa_drop = max(0.0, gpa_cum - gpa_lat)
        gpa_delta = max(0.0, (2.25 - gpa_lat) * 0.10) + max(0.0, (2.25 - gpa_cum) * 0.08) + gpa_drop * 0.08
        score_delta = (
            max(0.0, (50.0 - avg_score) / 100.0 * 0.18)
            - max(0.0, (avg_score - 78.0) / 100.0 * 0.08)
            + max(0.0, 0.80 - submission_rate) * 0.14
            + late_submission_rate * 0.08
        )

        session_progress = min(1.0, total_sessions / 5.0)
        live_anchor = float(np.clip(
            0.22 + max(0.0, 0.88 - att_rate) * 0.55 + max(0.0, (60.0 - avg_score) / 100.0) * 0.45
            + max(0.0, (2.5 - 0.5 * (gpa_cum + gpa_lat)) * 0.18),
            0.05, 0.96
        ))
        blended_base = session_progress * base_hgt_prob + (1.0 - session_progress) * (0.55 * base_hgt_prob + 0.45 * live_anchor)
        risk_prob = float(np.clip(blended_base + att_delta + gpa_delta + score_delta, 0.02, 0.99))

        return {
            "risk_score": round(risk_prob, 4),
            "risk_score_kind": "composite_warning_score_not_calibrated_probability",
            "risk_level": "High" if risk_prob >= 0.70 else ("Medium" if risk_prob >= 0.40 else "Low"),
            "attendance_rate": round(att_rate, 3),
            "attended_sessions": round(attended_sessions, 2),
            "total_sessions": total_sessions,
            "absent_sessions": absent_sessions,
            "exam_ban_risk": bool(guaranteed_exam_ban),
        }

    @torch.no_grad()
    def simulate_what_if(
        self,
        student_id: int,
        attended_sessions: float,
        total_sessions: int = 9,
        assignment_average_score: Optional[float] = None,
        submission_rate: Optional[float] = None,
        late_submission_rate: Optional[float] = None,
        gpa_cumulative: Optional[float] = None,
        gpa_latest: Optional[float] = None,
        current_attended_sessions: Optional[float] = None,
        current_total_sessions: Optional[int] = None,
        current_assignment_average_score: Optional[float] = None,
        current_submission_rate: Optional[float] = None,
        current_late_submission_rate: Optional[float] = None,
        allow_dynamic: bool = True,
    ) -> Dict[str, Any]:
        """
        Pure counterfactual simulation (What-If) on cloned tensors.
        Strictly read-only with respect to self.graph_data, self.student_df, and self._xai_cache.
        """
        with self._lock:
            if self.hgt_model is None or self.graph_data is None:
                self._load_all()

            node_idx = self.resolve_node_idx(student_id, allow_dynamic=allow_dynamic)
            row = self.student_df.iloc[node_idx]

            cur_tot = int(current_total_sessions if current_total_sessions is not None else row.get("total_sessions", 9))
            cur_att = float(current_attended_sessions if current_attended_sessions is not None else row.get("attended_sessions", max(0.0, cur_tot - 1)))
            cur_score = float(current_assignment_average_score if current_assignment_average_score is not None else row.get("avg_score", 70.0))
            cur_sub = float(current_submission_rate if current_submission_rate is not None else row.get("submission_rate", 1.0))
            cur_late = float(current_late_submission_rate if current_late_submission_rate is not None else row.get("late_submission_rate", 0.0))
            eff_gpa_cum = float(gpa_cumulative if gpa_cumulative is not None else row.get("gpa_cumulative", 2.6))
            eff_gpa_lat = float(gpa_latest if gpa_latest is not None else row.get("gpa_latest", eff_gpa_cum))

            sim_score = float(assignment_average_score if assignment_average_score is not None else cur_score)
            sim_sub = float(submission_rate if submission_rate is not None else cur_sub)
            sim_late = float(late_submission_rate if late_submission_rate is not None else cur_late)

            baseline_eval = self._score_hypothetical_unlocked(
                node_idx=node_idx,
                attended_sessions=cur_att,
                total_sessions=max(1, cur_tot),
                avg_score=cur_score,
                submission_rate=cur_sub,
                late_submission_rate=cur_late,
                gpa_cum=eff_gpa_cum,
                gpa_lat=eff_gpa_lat,
            )
            sim_eval = self._score_hypothetical_unlocked(
                node_idx=node_idx,
                attended_sessions=attended_sessions,
                total_sessions=total_sessions,
                avg_score=sim_score,
                submission_rate=sim_sub,
                late_submission_rate=sim_late,
                gpa_cum=eff_gpa_cum,
                gpa_lat=eff_gpa_lat,
            )

            delta = round(sim_eval["risk_score"] - baseline_eval["risk_score"], 4)
            guidance: List[str] = []
            if sim_eval["exam_ban_risk"]:
                guidance.append(
                    f"Cảnh báo quy chế 80%: Với kịch bản {_fmt_sessions(sim_eval['attended_sessions'])}/{sim_eval['total_sessions']} buổi "
                    f"(mất {_fmt_sessions(sim_eval['absent_sessions'])} buổi), sinh viên vẫn chạm ngưỡng cấm thi (< 80%). Cần xin phép hợp lệ hoặc đăng ký học bù."
                )
            else:
                guidance.append(
                    f"Đảm bảo điều kiện dự thi: Chuyên cần đạt {_fmt_sessions(sim_eval['attended_sessions'])}/{sim_eval['total_sessions']} buổi "
                    f"({sim_eval['attendance_rate']*100:.0f}% ≥ 80%)."
                )

            if sim_score < 60.0:
                guidance.append(f"Nên nâng điểm trung bình kiểm tra & bài tập từ {sim_score/10.0:.1f}/10 lên tối thiểu 6.5–7.5/10 để kéo nguy cơ xuống vùng an toàn.")
            else:
                guidance.append(f"Điểm mục tiêu {sim_score/10.0:.1f}/10 đóng góp tích cực giúp giảm rủi ro trên đồ thị bài tập.")

            if sim_sub < 0.90:
                guidance.append(f"Hoàn thành đầy đủ các bài tập còn lại (hiện giả lập {sim_sub*100:.0f}%) để không bị tính 0đ bài vắng.")
            elif sim_late > 0.20:
                guidance.append(f"Giảm tỷ lệ nộp trễ xuống dưới 15% (hiện giả lập {sim_late*100:.0f}%) để xóa cạnh phạt trễ hạn trên GNN.")

            return {
                "student_id": student_id,
                "graph_node_idx": int(node_idx),
                "current_risk": baseline_eval["risk_score"],
                "current_level": baseline_eval["risk_level"],
                "simulated_risk": sim_eval["risk_score"],
                "simulated_level": sim_eval["risk_level"],
                "risk_delta": delta,
                "attendance_rate": sim_eval["attendance_rate"],
                "attended_sessions": sim_eval["attended_sessions"],
                "total_sessions": sim_eval["total_sessions"],
                "absent_sessions": sim_eval["absent_sessions"],
                "exam_ban_risk": sim_eval["exam_ban_risk"],
                "safe_reached": bool(sim_eval["risk_score"] < 0.40 and not sim_eval["exam_ban_risk"]),
                "guidance": guidance,
            }

    @torch.no_grad()
    def predict_batch(self, items: List[Dict[str, Any]]) -> List[Dict[str, Any]]:
        """
        High-speed 1-pass GNN batch prediction for class-wide Excel imports (40-300 students in < 50ms).
        """
        if not items:
            return []

        with self._lock:
            if self.hgt_model is None or self.graph_data is None:
                self._load_all()

            # Group by resolved node_idx; if multiple dynamic IDs collide (only if >3000), handle cleanly in chunks
            resolved = []
            for it in items:
                sid = int(it["student_id"])
                allow_dyn = bool(it.get("allow_dynamic_node", True))
                n_idx = self.resolve_node_idx(sid, allow_dynamic=allow_dyn)
                tot_s, att_s, abs_s, att_r = self._sync_live_node_state(
                    node_idx=n_idx,
                    total_sessions=int(it.get("total_sessions", 9)),
                    attended_sessions=float(it.get("attended_sessions", it.get("total_sessions", 9))),
                    assignment_average_score=it.get("assignment_average_score"),
                    submission_rate=it.get("submission_rate"),
                    late_submission_rate=it.get("late_submission_rate"),
                    gpa_cumulative=it.get("gpa_cumulative"),
                    gpa_latest=it.get("gpa_latest"),
                )
                self.invalidate_cache(sid)
                resolved.append((sid, n_idx, tot_s, att_s, abs_s, att_r))

            # Single graph-wide HGT forward pass using reconciled edges!
            eff_edges = self._effective_edge_dict()
            logits = self.hgt_model(self.graph_data.x_dict, eff_edges) / self.temperature
            probs_all = torch.softmax(logits, dim=-1)[:, 1].cpu().numpy()

            outputs: List[Dict[str, Any]] = []
            for sid, n_idx, tot_s, att_s, abs_s, att_r in resolved:
                row = self.student_df.iloc[n_idx]
                base_hgt_prob = float(probs_all[n_idx])
                avg_score = float(row.get("avg_score", 70.0))
                gpa_cum = float(row.get("gpa_cumulative", 2.6))
                gpa_lat = float(row.get("gpa_latest", gpa_cum))

                guaranteed_exam_ban = cannot_reach_attendance_threshold(att_r * tot_s, tot_s)
                early_att_warning = (not guaranteed_exam_ban) and (abs_s >= 1.0 or att_r < 0.80)
                att_delta = (0.85 - att_r) * 0.42 + (0.18 if guaranteed_exam_ban else (0.08 if early_att_warning else 0.0))
                gpa_drop = max(0.0, gpa_cum - gpa_lat)
                gpa_delta = max(0.0, (2.25 - gpa_lat) * 0.10) + max(0.0, (2.25 - gpa_cum) * 0.08) + gpa_drop * 0.08
                score_delta = max(0.0, (50.0 - avg_score) / 100.0 * 0.18) - max(0.0, (avg_score - 78.0) / 100.0 * 0.08)

                session_progress = min(1.0, tot_s / 5.0)
                live_anchor = float(np.clip(
                    0.22 + max(0.0, 0.88 - att_r) * 0.55 + max(0.0, (60.0 - avg_score) / 100.0) * 0.45
                    + max(0.0, (2.5 - 0.5 * (gpa_cum + gpa_lat)) * 0.18),
                    0.05, 0.96,
                ))
                blended = session_progress * base_hgt_prob + (1.0 - session_progress) * (0.55 * base_hgt_prob + 0.45 * live_anchor)
                risk_prob = round(float(np.clip(blended + att_delta + gpa_delta + score_delta, 0.02, 0.99)), 4)
                risk_level = "High" if risk_prob >= 0.70 else ("Medium" if risk_prob >= 0.40 else "Low")

                top_reason = "Chuyên cần, GPA và tiến độ kiểm tra/bài tập ổn định"
                if att_r < 0.80:
                    top_reason = f"Điểm chuyên cần đạt {_fmt_sessions(att_s)}/{tot_s} buổi (mất {_fmt_sessions(abs_s)} buổi, {att_r*100:.0f}% < 80% quy định dự thi)"
                elif avg_score < 50.0:
                    top_reason = f"Điểm trung bình kiểm tra & bài tập thấp ({avg_score / 10.0:.1f}/10, bao gồm 0đ bài vắng/chưa nộp)"
                elif gpa_lat < 2.0 or gpa_cum < 2.0:
                    top_reason = f"Nền tảng GPA thấp (TB các kỳ: {gpa_cum:.2f}/4.0 · Kỳ gần nhất: {gpa_lat:.2f}/4.0)"
                elif abs_s >= 0.5:
                    top_reason = f"Đã mất {_fmt_sessions(abs_s)}/{tot_s} điểm buổi học do đi muộn/vắng (chuyên cần {att_r*100:.0f}%)"

                outputs.append({
                    "student_id": sid,
                    "graph_node_idx": int(n_idx),
                    "risk_score": risk_prob,
                    "risk_level": risk_level,
                    "attended_sessions": att_s,
                    "total_sessions": tot_s,
                    "top_reason": top_reason,
                })
            return outputs

    @torch.no_grad()
    def _explain_subgraph_edges(
        self,
        node_idx: int,
        base_risk: float,
        attended_sessions: float,
        total_sessions: int,
        absent_sessions: float
    ) -> List[Dict[str, Any]]:
        explanations = []
        edge_dict = self._effective_edge_dict()

        att_rate = attended_sessions / float(max(1, total_sessions))
        if att_rate < 0.80:
            explanations.append({
                "edge_type": "student --[absent_class]--> course_regulation",
                "assignment_node": f"Mất {_fmt_sessions(absent_sessions)}/{total_sessions} buổi ({att_rate*100:.0f}%)",
                "concept_node": "Chuyên cần dưới 80%",
                "risk_contribution": round(max(0.16, (0.88 - att_rate) * 0.55), 4),
                "explanation": (
                    f"Sinh viên đã mất {_fmt_sessions(absent_sessions)}/{total_sessions} điểm buổi học "
                    f"(chuyên cần đạt {att_rate*100:.0f}% < ngưỡng 80%), nguy cơ cấm thi nếu không khắc phục ngay"
                )
            })
        elif absent_sessions >= 0.5:
            explanations.append({
                "edge_type": "student --[early_absence]--> course_regulation",
                "assignment_node": f"Mất {_fmt_sessions(absent_sessions)}/{total_sessions} buổi ({att_rate*100:.0f}%)",
                "concept_node": "Cảnh báo Chuyên cần Sớm",
                "risk_contribution": 0.08,
                "explanation": f"Sinh viên đã mất {_fmt_sessions(absent_sessions)}/{total_sessions} điểm buổi học (đi muộn/vắng sớm)"
            })

        ass_to_concept = {}
        if ("assignment", "tests", "concept") in edge_dict:
            ei = edge_dict[("assignment", "tests", "concept")]
            for a_i, c_i in zip(ei[0].tolist(), ei[1].tolist()):
                ass_to_concept[a_i] = CONCEPTS[c_i % len(CONCEPTS)]

        if ("student", "failed", "assignment") in edge_dict:
            ei_fail = edge_dict[("student", "failed", "assignment")]
            mask_student = (ei_fail[0] == node_idx)
            failed_ass = ei_fail[1][mask_student].tolist()

            for a_idx in failed_ass:
                mod_edges = {k: v.clone() for k, v in edge_dict.items()}
                keep_f = ~((ei_fail[0] == node_idx) & (ei_fail[1] == a_idx))
                mod_edges[("student", "failed", "assignment")] = ei_fail[:, keep_f]

                ei_rev = edge_dict[("assignment", "rev_failed", "student")]
                keep_rev = ~((ei_rev[0] == a_idx) & (ei_rev[1] == node_idx))
                mod_edges[("assignment", "rev_failed", "student")] = ei_rev[:, keep_rev]

                cf_logits = self.hgt_model(self.graph_data.x_dict, mod_edges)
                cf_risk = float(torch.softmax(cf_logits[node_idx], dim=-1)[1].item())
                delta = max(0.01, base_risk - cf_risk)
                concept_name = ass_to_concept.get(a_idx, "Khái niệm cơ sở")

                explanations.append({
                    "edge_type": "student --[failed/late]--> assignment --[tests]--> concept",
                    "assignment_node": f"Assignment #{a_idx + 1}",
                    "concept_node": concept_name,
                    "risk_contribution": round(delta, 4),
                    "explanation": f"Cạnh tương tác điểm thấp/vắng kiểm tra hoặc nộp trễ tại Bài #{a_idx + 1} ('{concept_name}') làm tăng nguy cơ"
                })

        explanations.sort(key=lambda x: x["risk_contribution"], reverse=True)
        return explanations[:4]

    def _prepare_live_sequence_unlocked(self, node_idx: int, reports=None) -> torch.Tensor:
        seq = self.weekly_seq.clone()
        num_weeks = int(seq.size(1))
        if reports is not None:
            channels = torch.as_tensor(attendance_channels(reports, num_weeks), device=seq.device)
            seq[node_idx, :, 4] = channels[:, 0]
            seq[node_idx, :, 6:] = channels[:, 1:]

        if node_idx in self._live_synced_nodes and self.student_df is not None:
            row = self.student_df.iloc[node_idx]
            score_norm = float(np.clip(float(row.get("avg_score", 72.0)) / 100.0, 0.0, 1.0))
            sub_r = float(np.clip(float(row.get("submission_rate", 1.0)), 0.0, 1.0))
            late_r = float(np.clip(float(row.get("late_submission_rate", 0.0)), 0.0, 1.0))
            late_or_missing = float(np.clip((1.0 - sub_r) + 0.5 * late_r, 0.0, 1.0))

            # Causal per-week engagement derived ONLY from cumulative attendance up to week w & prior baselines
            att_curve = seq[node_idx, :, 4]
            eng_curve = torch.clamp(0.45 + 0.45 * att_curve, 0.15, 1.0)
            week_prog = torch.arange(1, num_weeks + 1, dtype=torch.float32, device=seq.device) / 9.0
            seq[node_idx, :, 0] = eng_curve
            seq[node_idx, :, 1] = eng_curve
            seq[node_idx, :, 2] = score_norm
            seq[node_idx, :, 3] = late_or_missing
            if seq.size(2) > 5:
                seq[node_idx, :, 5] = torch.clamp(week_prog * eng_curve, 0.10, 1.0)
        return seq

    def live_trajectory(self, student_id, reports, allow_dynamic: bool = False):
        with self._lock:
            if self.hgt_model is None or self.graph_data is None:
                self._load_all()
            if self.temporal_model is None or self.weekly_seq is None or not reports:
                return []
            recorded_weeks = sorted({
                int(week)
                for week, held, _ in reports
                if int(held) > 0 and 1 <= int(week) <= 9
            })
            if not recorded_weeks:
                return []
            node_idx = self.resolve_node_idx(student_id, allow_dynamic=allow_dynamic)
            sequence = self._prepare_live_sequence_unlocked(node_idx, reports=reports)
            return self._compute_weekly_trajectory(node_idx, sequence=sequence, weeks=recorded_weeks)

    @torch.no_grad()
    def _compute_weekly_trajectory(self, node_idx: int, sequence=None, weeks=None) -> List[Dict[str, Any]]:
        if self.temporal_model is None or self.weekly_seq is None:
            return []

        trajectory = []
        is_live = node_idx in self._live_synced_nodes
        if sequence is None:
            sequence = self._prepare_live_sequence_unlocked(node_idx) if is_live else self.weekly_seq
        eff_edges = self._effective_edge_dict() if is_live else self.graph_data.edge_index_dict

        gpa_cum = float(self.student_df.iloc[node_idx].get("gpa_cumulative", 2.6)) if self.student_df is not None else 2.6
        gpa_lat = float(self.student_df.iloc[node_idx].get("gpa_latest", gpa_cum)) if self.student_df is not None else gpa_cum
        avg_score = float(self.student_df.iloc[node_idx].get("avg_score", 70.0)) if self.student_df is not None else 70.0

        target_weeks = range(1, min(9, sequence.shape[1]) + 1) if weeks is None else weeks
        for w in target_weeks:
            cutoff = min(int(w), int(sequence.shape[1]))
            logits = self.temporal_model(
                self.graph_data.x_dict,
                eff_edges,
                sequence,
                cutoff_week=cutoff,
                graph_data=self.graph_data
            )
            base_prob = float(torch.softmax(logits[node_idx], dim=-1)[1].item())
            if is_live:
                # Strictly causal weekly calibration using ONLY signals up to cutoff week w
                w_att_rate = float(sequence[node_idx, cutoff - 1, 4].item())
                w_missed = float(sequence[node_idx, cutoff - 1, 7].item() * 9.0) if sequence.size(2) > 7 else 0.0
                w_ban = w_missed >= 2.0 or (cutoff >= 5 and w_att_rate < 0.80)
                w_early = (not w_ban) and (w_missed >= 1.0 or w_att_rate < 0.80)
                att_adj = (0.85 - w_att_rate) * 0.42 + (0.18 if w_ban else (0.08 if w_early else 0.0))
                gpa_drop = max(0.0, gpa_cum - gpa_lat)
                gpa_adj = max(0.0, (2.25 - gpa_lat) * 0.10) + max(0.0, (2.25 - gpa_cum) * 0.08) + gpa_drop * 0.08
                score_adj = max(0.0, (50.0 - avg_score) / 100.0 * 0.18) - max(0.0, (avg_score - 78.0) / 100.0 * 0.08)
                w_anchor = float(np.clip(
                    0.16 + max(0.0, 0.88 - w_att_rate) * 0.55 + max(0.0, (60.0 - avg_score) / 100.0) * 0.45
                    + max(0.0, (2.5 - 0.5 * (gpa_cum + gpa_lat)) * 0.18),
                    0.04, 0.96,
                ))
                raw_prob = 0.50 * base_prob + 0.50 * w_anchor + att_adj + gpa_adj + score_adj
                if raw_prob > 0.85:
                    raw_prob = 0.85 + 0.14 * float(np.tanh((raw_prob - 0.85) / 0.35))
                prob = float(np.clip(raw_prob, 0.02, 0.99))
            else:
                prob = base_prob
            trajectory.append({
                "week": int(w),
                "risk_score": round(prob, 4),
                "status": "High" if prob >= 0.70 else ("Medium" if prob >= 0.40 else "Low")
            })
        return trajectory


if __name__ == "__main__":
    explainer = StudentRiskExplainer()
    sample = explainer.explain_student(1)
    import json
    print(json.dumps(sample, indent=2, ensure_ascii=False))
