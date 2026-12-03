import numpy as np
import pandas as pd
import torch
from torch_geometric.data import HeteroData

from gnn.causal_data import assessment_weeks, event_week, UNKNOWN_WEEK, cannot_reach_attendance_threshold
from gnn.build_graph import _build_leakage_free_peer_edges
from gnn.temporal_model import filter_edges_by_cutoff_week, TemporalHGTModel


def test_late_submission_does_not_appear_at_deadline_or_at_week16():
    rows = pd.DataFrame({"date": [7, 7], "date_submitted": [28, 140]})
    submitted, scored = assessment_weeks(rows)
    assert submitted.tolist() == [5, 21]
    assert scored.tolist() == [UNKNOWN_WEEK, UNKNOWN_WEEK]


def test_scores_require_a_valid_publication_time():
    rows = pd.DataFrame({"date_submitted": [14, 14, 14], "score_available_day": [21, 7, np.nan]})
    _, scored = assessment_weeks(rows)
    assert scored.tolist() == [4, UNKNOWN_WEEK, UNKNOWN_WEEK]


def test_week_boundaries_and_far_future_are_not_clamped():
    assert event_week(pd.Series([0, 6, 7, 112, 224])).tolist() == [1, 1, 2, 17, 33]


def test_future_activity_cannot_change_week_one_peer_topology():
    frame = pd.DataFrame({"node_idx": range(5), "code_module": ["A"] * 5,
                          "studied_credits_norm": [1, 1, 0.5, 0.5, 2], "num_of_prev_attempts": [0, 1, 0, 1, 2],
                          "attendance_rate": [1, 0, 1, 0, 1], "submission_rate": [1, 0, 1, 0, 1],
                          "gpa_cumulative_norm": [1, 0, 1, 0, 1], "gpa_latest_norm": [1, 0, 1, 0, 1]})
    before = _build_leakage_free_peer_edges(frame, np.array([True, True, True, False, False]), 2)
    frame[["attendance_rate", "submission_rate", "gpa_cumulative_norm", "gpa_latest_norm"]] = 0.123
    assert before == _build_leakage_free_peer_edges(frame, np.array([True, True, True, False, False]), 2)


def test_week16_still_filters_unobserved_edges_and_features():
    graph = HeteroData()
    kind = ("student", "passed", "assignment")
    graph[kind].edge_index = torch.tensor([[0, 1, 2], [0, 0, 0]])
    graph[kind].edge_week = torch.tensor([4, 17, UNKNOWN_WEEK])
    assert filter_edges_by_cutoff_week(graph, {kind: graph[kind].edge_index}, 16)[kind].size(1) == 1
    full = torch.ones(2, 10)
    observed = torch.zeros(2, 16, 10)
    early = TemporalHGTModel._build_causal_student_features(None, full, observed, 16)
    assert torch.equal(early[:, 3], torch.zeros(2))


def test_attendance_shortfall_uses_remaining_sessions_not_current_rate():
    assert not cannot_reach_attendance_threshold(3.5, 5)  # Can finish 7.5/9.
    assert cannot_reach_attendance_threshold(3, 5)  # At most 7/9.
    assert not cannot_reach_attendance_threshold(7.5, 9)
    assert not cannot_reach_attendance_threshold(0, 0)
