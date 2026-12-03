"""API smoke tests (FastAPI TestClient, lifespan/watcher not started)."""
import pytest
from fastapi.testclient import TestClient

import main

client = TestClient(main.app, headers={"X-Service-Key": main.security_settings.service_key})


def test_health():
    r = client.get("/api/health")
    assert r.status_code == 200
    assert r.json()["status"] == "online"


def test_production_api_authentication_and_private_documentation():
    anonymous = TestClient(main.app)
    assert anonymous.get("/api/predict/risk/1").status_code == 401
    assert anonymous.post("/api/models/reload").status_code == 401
    assert anonymous.get("/api/health").json() == {"status": "online"}
    assert client.get("/docs").status_code == 404
    assert client.get("/openapi.json").status_code == 404
    assert client.post("/api/models/reload").status_code == 404
    assert client.post("/api/rag/sync").status_code == 404


def test_nonfinite_and_oversized_inputs_rejected_without_reflecting_student_data():
    response = client.post("/api/agent/chat", content=(
        '{"message":"secret-student-context","student_facts":'
        '{"attended":NaN,"total":9,"grade":6,"gpa":2.5,"late_rate":0,"risk":0.5}}'
    ), headers={"Content-Type": "application/json"})
    assert response.status_code == 422
    assert "secret-student-context" not in response.text
    assert client.post("/api/agent/chat", json={"message": "x" * 2001}).status_code == 422
    assert client.get("/api/predict/risk/-1").status_code == 422


def test_feature_importance_endpoint():
    r = client.get("/api/models/feature-importance")
    assert r.status_code == 200
    body = r.json()
    assert isinstance(body.get("features"), list) and len(body["features"]) > 0
    assert "model" in body and "method" in body


def test_data_quality_endpoint():
    r = client.get("/api/data/quality")
    assert r.status_code == 200
    body = r.json()
    assert isinstance(body, dict) and len(body) > 0


def test_benchmark_endpoints():
    for path in ["/api/models/benchmark", "/api/models/early-warning", "/api/models/ablation", "/api/models/calibration", "/api/models/feature-importance"]:
        r = client.get(path)
        assert r.status_code == 200, path
        body = r.json()
        assert isinstance(body, dict) and len(body) > 0, path
    bench = client.get("/api/models/benchmark").json()
    assert "HGT (HeteroGNN)" in bench and "Random Forest" in bench
    fi = client.get("/api/models/feature-importance").json()
    assert isinstance(fi.get("features"), list) and len(fi["features"]) > 0


@pytest.mark.parametrize("student_id", [1, 2, 150, 300])
def test_predict_risk_contract(student_id):
    r = client.get(f"/api/predict/risk/{student_id}?refresh=true")
    assert r.status_code == 200
    body = r.json()
    assert body["model_used"].startswith("StudentRiskHGT")
    assert body["risk_score_kind"] == "composite_warning_score_not_calibrated_probability"
    assert body["model_validation_status"] == "unvalidated_legacy"
    assert body["trajectory_kind"] == "learned_temporal_prediction"
    assert 0.0 <= body["risk_score"] <= 1.0
    assert body["risk_level"] in {"High", "Medium", "Low"}
    assert "vle_active_days" in body
    keys = {a["feature_key"] for a in body["feature_attributions"]}
    assert {"active_days_norm", "gpa_cumulative_norm", "gpa_latest_norm"} <= keys and len(keys) == 10
    assert [p["week"] for p in body["early_warning_trajectory"]] == list(range(1, 10))


def test_attendance_update_changes_risk():
    good = client.post("/api/predict/attendance/5", json={"attended_sessions": 9, "total_sessions": 9}).json()
    bad = client.post("/api/predict/attendance/5", json={"attended_sessions": 4, "total_sessions": 9}).json()
    assert bad["absent_sessions"] == 5
    assert bad["risk_score"] > good["risk_score"]


def test_imported_grade_and_partial_attendance_reach_live_prediction():
    response = client.post("/api/predict/attendance/2", json={
        "attended_sessions": 1, "total_sessions": 2, "assignment_average_score": 73.5,
        "weeks": [{"week": 1, "held": 2, "present": 1}],
    })
    assert response.status_code == 200
    profile = response.json()
    assert profile["avg_assignment_score"] == 73.5
    assert profile["attendance_rate"] == 0.5
    assert profile["total_sessions"] == 2
    assert profile["trajectory_kind"] == "learned_temporal_prediction"
    assert [p["week"] for p in profile["early_warning_trajectory"]] == [1]


def test_attendance_validation():
    r = client.post("/api/predict/attendance/5", json={"attended_sessions": -1, "total_sessions": 9})
    assert r.status_code == 422


@pytest.mark.parametrize("path", ["/api/predict/risk/999999", "/api/explain/999999"])
def test_unknown_student_is_not_mapped_to_another_student(path):
    assert client.get(path).status_code == 404

def test_live_weekly_predictions_cover_only_recorded_weeks():
    url = "/api/predict/attendance/1"
    payload = {"attended_sessions": 5, "weeks": []}
    empty_resp = client.post(url, json=payload).json()
    assert empty_resp["early_warning_trajectory"] == []
    assert empty_resp["trajectory_kind"] == "unavailable"
    payload["weeks"] = [{"week": w, "held": 1, "present": 0} for w in (1, 2, 3)]
    closed_resp = client.post(url, json=payload).json()
    assert [p["week"] for p in closed_resp["early_warning_trajectory"]] == [1, 2, 3]
    assert closed_resp["trajectory_kind"] == "learned_temporal_prediction"


def test_advisor_distinguishes_course_length_from_recorded_sessions():
    facts = {"attended": 2, "total": 5, "grade": 6, "gpa": 2.5, "late_rate": 0, "risk": 0.6}
    for question in ("Phần chuyên cần tính 16 buổi đúng không?", "Học kỳ có bao nhiêu buổi?"):
        assert "9 buổi" in client.post("/api/agent/chat", json={"message": question}).json()["reply"]
    payload = {"message": "Tỉ lệ chuyên cần hiện tại của tôi là bao nhiêu?", "student_facts": facts}
    reply = client.post("/api/agent/chat", json=payload).json()["reply"]
    assert all(text in reply for text in ("9 buổi", "45 tiết", "2/5", "40%"))
    facts["total"] = 16
    assert client.post("/api/agent/chat", json=payload).status_code == 422


def test_zero_token_absent_student_lookup():
    scope = (
        "Tổng số: 2 sinh viên (Nguy cơ cao: 1, Nguy cơ vừa: 0, An toàn: 1).\n"
        "- Nguyễn Văn A (SV001, CS01): Nguy cơ cao (82%), điểm danh 6/9 buổi, đã làm 3/5 bài tập, điểm TB 4.5/10, GPA 2.10 (kỳ gần nhất 1.90).\n"
        "- Trần Thị B (SV002, CS01): An toàn (12%), điểm danh 9/9 buổi, đã làm 5/5 bài tập, điểm TB 8.5/10, GPA 3.40 (kỳ gần nhất 3.50)."
    )
    resp = client.post("/api/agent/chat", json={"message": "Lớp có ai vắng học nguy cơ cấm thi?", "scope_summary": scope})
    assert resp.status_code == 200
    reply = resp.json()["reply"]
    assert "Nguyễn Văn A" in reply and "Vắng 3/9 buổi" in reply and "Trần Thị B" not in reply


def test_nine_sessions_and_late_half_credit_and_multi_gpa():
    weeks = [{"week": w, "held": 1, "present": 0.5 if w in (1, 9) else 1.0} for w in range(1, 10)]
    resp = client.post("/api/predict/attendance/1", json={
        "attended_sessions": 8.0,
        "total_sessions": 9,
        "assignment_average_score": 45.0,
        "submission_rate": 0.5,
        "late_submission_rate": 0.5,
        "gpa_cumulative": 2.40,
        "gpa_latest": 1.60,
        "weeks": weeks,
    })
    assert resp.status_code == 200
    data = resp.json()
    assert data["attended_sessions"] == 8.0
    assert data["absent_sessions"] == 1.0
    assert data["gpa"] == 2.40 and data["gpa_latest"] == 1.60
    assert data["trajectory_kind"] == "learned_temporal_prediction"
    assert [p["week"] for p in data["early_warning_trajectory"]] == list(range(1, 10))


def test_ego_graph_endpoint_and_privacy_filter():
    r_full = client.get("/api/explain/1/ego-graph?include_peers=true")
    assert r_full.status_code == 200
    full_graph = r_full.json()
    assert full_graph["center_node_id"] == "student_1"
    node_types = {n["node_type"] for n in full_graph["nodes"]}
    assert {"student", "course", "attendance", "gpa"} <= node_types
    assert full_graph["summary"]["total_nodes"] == len(full_graph["nodes"])
    assert full_graph["summary"]["total_edges"] == len(full_graph["edges"])

    r_student = client.get("/api/explain/1/ego-graph?include_peers=false")
    assert r_student.status_code == 200
    student_graph = r_student.json()
    assert "peer" not in {n["node_type"] for n in student_graph["nodes"]}
    assert student_graph["summary"]["includes_peers"] is False


def test_what_if_simulation_reduces_risk_without_mutating_state():
    # Snapshot original state of student 3
    before = client.get("/api/predict/risk/3?refresh=true").json()

    # Simulate bad scenario vs improved scenario
    worse = client.post("/api/predict/what-if/3", json={
        "attended_sessions": 4.0,
        "total_sessions": 9,
        "assignment_average_score": 35.0,
        "submission_rate": 0.40,
        "late_submission_rate": 0.60,
        "allow_dynamic_node": False,
    })
    assert worse.status_code == 200
    w_body = worse.json()
    assert w_body["exam_ban_risk"] is True

    better = client.post("/api/predict/what-if/3", json={
        "attended_sessions": 9.0,
        "total_sessions": 9,
        "assignment_average_score": 88.0,
        "submission_rate": 1.0,
        "late_submission_rate": 0.0,
        "allow_dynamic_node": False,
    })
    assert better.status_code == 200
    b_body = better.json()
    assert b_body["exam_ban_risk"] is False
    assert b_body["simulated_risk"] < w_body["simulated_risk"]
    assert len(b_body["guidance"]) >= 2

    # Verify live graph state of student 3 was NOT mutated at all
    after = client.get("/api/predict/risk/3").json()
    assert after["risk_score"] == before["risk_score"]
    assert after["attended_sessions"] == before["attended_sessions"]


def test_batch_predict_endpoint_fast_and_consistent():
    payload = {
        "items": [
            {"student_id": 10, "attended_sessions": 9.0, "total_sessions": 9, "assignment_average_score": 85.0, "submission_rate": 1.0, "late_submission_rate": 0.0},
            {"student_id": 11, "attended_sessions": 4.0, "total_sessions": 9, "assignment_average_score": 30.0, "submission_rate": 0.4, "late_submission_rate": 0.5},
        ]
    }
    r = client.post("/api/predict/batch", json=payload)
    assert r.status_code == 200
    body = r.json()
    assert body["count"] == 2
    res_by_id = {it["student_id"]: it for it in body["results"]}
    assert res_by_id[11]["risk_score"] > res_by_id[10]["risk_score"]



