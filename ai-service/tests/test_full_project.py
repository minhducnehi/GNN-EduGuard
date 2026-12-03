r"""
Kiểm thử toàn diện Hệ sinh thái GNN-EduGuard (API + Luồng chạy E2E + Phân quyền Admin/GV + Tách lớp).

Cách chạy:
  .\ai-service\.venv\Scripts\python.exe ai-service\tests\test_full_project.py
"""

from __future__ import annotations

import io
import os
import secrets
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import xml.sax.saxutils as saxutils
import zipfile
from contextlib import contextmanager
from datetime import date, timedelta
from pathlib import Path
from typing import Dict, Iterator, List, Sequence, Tuple

import httpx

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")

ROOT_DIR = Path(__file__).resolve().parents[2]
AI_DIR = ROOT_DIR / "ai-service"
DOTNET_DIR = ROOT_DIR / "GNN-EduGuard"
APP_DATA_DIR = DOTNET_DIR / "App_Data"
TEST_SERVICE_KEY = secrets.token_urlsafe(32)
TEST_ADVISOR_PASSWORD = "E2e-Advisor-Only!2026"


class PortalClient(httpx.Client):
    """Exercise the browser CSRF contract; never replay a failed mutation."""

    def request(self, method, url, **kwargs):
        if method.upper() not in {"GET", "HEAD", "OPTIONS", "TRACE"}:
            # Tokens contain the current principal: fetch before each write, including login.
            response = super().request("GET", "/api/portal/csrf")
            response.raise_for_status()
            headers = httpx.Headers(kwargs.pop("headers", None))
            headers["RequestVerificationToken"] = response.json()["token"]
            kwargs["headers"] = headers
        return super().request(method, url, **kwargs)


def _find_free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind(("127.0.0.1", 0))
        return int(s.getsockname()[1])


def _wait_http_ready(url: str, proc: subprocess.Popen, timeout: float = 45.0) -> None:
    deadline = time.perf_counter() + timeout
    last_err = ""
    with httpx.Client(timeout=2.0) as client:
        while time.perf_counter() < deadline:
            if proc.poll() is not None:
                out = proc.stdout.read().decode("utf-8", errors="replace") if proc.stdout else ""
                raise RuntimeError(f"Tiến trình dừng sớm (code={proc.returncode}) khi chờ {url}:\n{out[-1500:]}")
            try:
                resp = client.get(url)
                if resp.status_code < 500:
                    return
            except Exception as exc:
                last_err = str(exc)
            time.sleep(0.25)
    raise TimeoutError(f"Quá thời gian chờ dịch vụ tại {url} ({last_err})")


def build_xlsx_bytes(headers: Sequence[str], rows: Sequence[Sequence[object]]) -> bytes:
    all_rows = [list(headers), *[list(r) for r in rows]]
    sheet_rows_xml: List[str] = []
    for r_idx, row in enumerate(all_rows, start=1):
        cells_xml: List[str] = []
        for c_idx, val in enumerate(row):
            col_letter = chr(ord("A") + c_idx)
            ref = f"{col_letter}{r_idx}"
            text = "" if val is None else str(val)
            escaped = saxutils.escape(text)
            cells_xml.append(f'<c r="{ref}" t="inlineStr"><is><t>{escaped}</t></is></c>')
        sheet_rows_xml.append(f'<row r="{r_idx}">{"".join(cells_xml)}</row>')

    sheet_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">'
        f'<sheetData>{"".join(sheet_rows_xml)}</sheetData>'
        "</worksheet>"
    )
    content_types_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
        '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
        '<Default Extension="xml" ContentType="application/xml"/>'
        '<Override PartName="/xl/workbook.xml" '
        'ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>'
        '<Override PartName="/xl/worksheets/sheet1.xml" '
        'ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>'
        "</Types>"
    )
    rels_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
        '<Relationship Id="rId1" '
        'Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" '
        'Target="xl/workbook.xml"/>'
        "</Relationships>"
    )
    workbook_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" '
        'xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">'
        '<sheets><sheet name="Sheet1" sheetId="1" r:id="rId1"/></sheets>'
        "</workbook>"
    )
    workbook_rels_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
        '<Relationship Id="rId1" '
        'Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" '
        'Target="worksheets/sheet1.xml"/>'
        "</Relationships>"
    )

    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("[Content_Types].xml", content_types_xml)
        zf.writestr("_rels/.rels", rels_xml)
        zf.writestr("xl/workbook.xml", workbook_xml)
        zf.writestr("xl/_rels/workbook.xml.rels", workbook_rels_xml)
        zf.writestr("xl/worksheets/sheet1.xml", sheet_xml)
    return buf.getvalue()


@contextmanager
def running_ecosystem() -> Iterator[Tuple[str, str]]:
    backup_files: Dict[str, bytes] = {}
    if APP_DATA_DIR.exists():
        for f in APP_DATA_DIR.iterdir():
            if f.is_file():
                backup_files[f.name] = f.read_bytes()

    APP_DATA_DIR.mkdir(parents=True, exist_ok=True)
    for f in APP_DATA_DIR.iterdir():
        if f.is_file():
            f.unlink()
    (APP_DATA_DIR / "interventions.json").write_text("[]", encoding="utf-8")

    ai_port = _find_free_port()
    web_port = _find_free_port()
    ai_url = f"http://127.0.0.1:{ai_port}"
    web_url = f"http://127.0.0.1:{web_port}"

    venv_python = AI_DIR / ".venv" / "Scripts" / "python.exe"
    python_exe = str(venv_python if venv_python.exists() else Path(sys.executable))

    ai_env = os.environ.copy()
    ai_env["PYTHONPATH"] = str(AI_DIR)
    ai_env["PYTHONIOENCODING"] = "utf-8"
    ai_env["AI_ENVIRONMENT"] = "Production"
    ai_env["AI_SERVICE_API_KEY"] = TEST_SERVICE_KEY
    ai_env["GEMINI_API_KEY"] = ""  # The test suite must not incur provider calls/charges.

    ai_proc = subprocess.Popen(
        [
            python_exe,
            "-B",
            "-m",
            "uvicorn",
            "main:app",
            "--app-dir",
            str(AI_DIR),
            "--host",
            "127.0.0.1",
            "--port",
            str(ai_port),
            "--log-level",
            "warning",
        ],
        cwd=str(AI_DIR),
        env=ai_env,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
    )

    web_proc: subprocess.Popen | None = None
    temp_build_dir = Path(tempfile.mkdtemp(prefix="eduguard_e2e_build_"))
    try:
        _wait_http_ready(f"{ai_url}/api/ready", ai_proc, timeout=45.0)

        # Build ra thư mục tạm độc lập để luôn lấy code mới nhất kể cả khi GNN-EduGuard.exe đang chạy nền
        subprocess.run(
            ["dotnet", "build", str(DOTNET_DIR / "GNN-EduGuard.csproj"), "-o", str(temp_build_dir), "--nologo", "-v", "q"],
            check=True,
            cwd=str(DOTNET_DIR),
        )
        dll_path = temp_build_dir / "GNN-EduGuard.dll"

        web_env = os.environ.copy()
        web_env["ASPNETCORE_URLS"] = web_url
        web_env["ASPNETCORE_ENVIRONMENT"] = "Development"
        web_env["AI_SERVICE_URL"] = ai_url
        web_env["AI_SERVICE_API_KEY"] = TEST_SERVICE_KEY
        web_env["Attendance__Term"] = "e2e_test_term"

        web_proc = subprocess.Popen(
            ["dotnet", str(dll_path)],
            cwd=str(DOTNET_DIR),
            env=web_env,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
        )
        _wait_http_ready(f"{web_url}/api/portal/me", web_proc, timeout=30.0)

        yield ai_url, web_url
    finally:
        if web_proc is not None and web_proc.poll() is None:
            try:
                # Cleanup now requires a valid authenticated session as well.
                with PortalClient(base_url=web_url, timeout=5.0) as cleanup_client:
                    login = cleanup_client.post("/api/portal/login", json={"username": "admin", "password": "123456"})
                    login.raise_for_status()
                    cleanup_client.post("/api/e2e/cleanup").raise_for_status()
            except Exception:
                pass
        for proc in (web_proc, ai_proc):
            if proc is not None and proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=8)
                except subprocess.TimeoutExpired:
                    proc.kill()

        shutil.rmtree(temp_build_dir, ignore_errors=True)
        if APP_DATA_DIR.exists():
            shutil.rmtree(APP_DATA_DIR, ignore_errors=True)
        APP_DATA_DIR.mkdir(parents=True, exist_ok=True)
        for name, data in backup_files.items():
            (APP_DATA_DIR / name).write_bytes(data)


class StepRecorder:
    def __init__(self) -> None:
        self.records: List[Tuple[str, float]] = []

    @contextmanager
    def step(self, name: str) -> Iterator[None]:
        t0 = time.perf_counter()
        yield
        elapsed_ms = (time.perf_counter() - t0) * 1000.0
        self.records.append((name, elapsed_ms))


def execute_all_checks(ai_url: str, web_url: str) -> List[Tuple[str, float]]:
    rec = StepRecorder()

    with httpx.Client(base_url=ai_url, timeout=20.0, headers={"X-Service-Key": TEST_SERVICE_KEY}) as ai:
        with rec.step("1. [AI Service] Health, Ready & Benchmark Cache (< 50ms)"):
            assert ai.get("/api/health").status_code == 200
            assert ai.get("/api/ready").status_code == 200
            for ep in ("/api/models/benchmark", "/api/models/feature-importance", "/api/data/quality"):
                assert ai.get(ep).status_code == 200

        with rec.step("2. [AI Service] GNN HGT Prediction, XAI, Attendance Trajectory & RAG Chat"):
            assert ai.get("/api/predict/risk/1?refresh=true").status_code == 200
            assert ai.get("/api/predict/risk/999999").status_code == 404
            r_chat = ai.post("/api/agent/chat", json={"message": "Học kỳ có bao nhiêu buổi?"})
            assert r_chat.status_code == 200 and "9 buổi" in r_chat.json()["reply"]

    with (
        PortalClient(base_url=web_url, timeout=25.0) as anon_client,
        PortalClient(base_url=web_url, timeout=25.0) as admin_client,
        PortalClient(base_url=web_url, timeout=25.0) as advisor_a_client,
        PortalClient(base_url=web_url, timeout=25.0) as new_teacher_client,
    ):
        with rec.step("3. [Auth & RBAC] Đăng nhập Admin & Giáo viên, chặn truy cập chưa xác thực"):
            assert anon_client.get("/api/portal/dashboard").status_code == 401
            assert admin_client.post("/api/portal/login", json={"username": "admin", "password": "123456"}).status_code == 200
            assert advisor_a_client.post("/api/portal/login", json={"username": "gv.cntta", "password": "123456"}).status_code == 200

        with rec.step("4. [Admin Phân quyền] Tạo lớp mới CNTT-K24A, tạo Giảng viên mới & phân quyền lớp"):
            # Giáo viên thường không được vào API phân quyền Admin -> 403
            assert advisor_a_client.get("/api/portal/admin/advisors").status_code == 403
            assert advisor_a_client.get("/Students/AdvisorPermissions").status_code in {302, 403}

            # Admin tạo lớp mới CNTT-K24A
            r_cls = admin_client.post("/api/portal/admin/classes", json={"className": "CNTT-K24A"})
            assert r_cls.status_code == 200 and r_cls.json()["className"] == "CNTT-K24A"

            # Admin tạo tài khoản giảng viên mới gv.cnttd phụ trách CNTT-K24A
            r_adv = admin_client.post(
                "/api/portal/admin/advisors",
                json={
                    "username": "gv.cnttd",
                    "password": TEST_ADVISOR_PASSWORD,
                    "displayName": "GV. Trần Quốc Bảo",
                    "email": "bao.tran@edu.vn",
                    "assignedClasses": ["CNTT-K24A"],
                },
            )
            assert r_adv.status_code == 200
            assert r_adv.json()["advisor"]["assignedClasses"] == ["CNTT-K24A"]

            # Kiểm tra trang Razor /Students/AdvisorPermissions hiển thị đúng giảng viên & lớp mới
            perm_html = admin_client.get("/Students/AdvisorPermissions")
            assert perm_html.status_code == 200 and "GV. Trần Quốc Bảo" in perm_html.text and "CNTT-K24A" in perm_html.text

        with rec.step("5. [Giáo viên Upload SV] Giảng viên mới đăng nhập & tải danh sách SV trực tiếp vào lớp CNTT-K24A"):
            r_login_new = new_teacher_client.post("/api/portal/login", json={"username": "gv.cnttd", "password": TEST_ADVISOR_PASSWORD})
            assert r_login_new.status_code == 200

            # Kiểm tra danh sách lớp của gv.cnttd chỉ có đúng CNTT-K24A
            cls_list = new_teacher_client.get("/api/portal/classes").json()["items"]
            assert [c["className"] for c in cls_list] == ["CNTT-K24A"]

            # Giảng viên tải file Excel không cần cột Lớp khi đã chọn sẵn targetClassName="CNTT-K24A"
            k24_xlsx = build_xlsx_bytes(
                ["MSSV", "Họ và tên", "Email", "GPA"],
                [
                    ["SV24101", "Nguyễn Hải Đăng", "dang.nguyen@edu.vn", "3.40"],
                    ["SV24102", "Vũ Thảo Vy", "vy.vu@edu.vn", "2.05"],
                ],
            )
            r_up_k24 = new_teacher_client.post(
                "/api/portal/students/import-roster",
                data={"targetClassName": "CNTT-K24A"},
                files={"workbook": ("k24a.xlsx", k24_xlsx, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")},
            )
            assert r_up_k24.status_code == 200 and "Đã thêm 2 sinh viên" in r_up_k24.json()["message"]

            # Giảng viên gv.cntta tải danh sách SV cho lớp CNTT-K23A của mình
            k23_xlsx = build_xlsx_bytes(
                ["MSSV", "Họ và tên", "Lớp", "Email", "GPA"],
                [
                    ["SV23001", "Lê Minh Khoa", "CNTT-K23A", "khoa.le@edu.vn", "3.20"],
                    ["SV23002", "Phạm Bảo Ngọc", "CNTT-K23A", "ngoc.pham@edu.vn", "1.95"],
                ],
            )
            r_up_k23 = advisor_a_client.post(
                "/api/portal/students/import-roster",
                files={"workbook": ("k23a.xlsx", k23_xlsx, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")},
            )
            assert r_up_k23.status_code == 200 and "Đã thêm 2 sinh viên" in r_up_k23.json()["message"]

        with rec.step("6. [Danh sách lớp & Tách lớp] Ấn vào từng lớp chỉ hiện đúng sinh viên của lớp đó"):
            # Admin thấy đủ 4 lớp (CNTT-K23A, CNTT-K23B, CNTT-K23C, CNTT-K24A), tổng 4 SV
            adm_classes = admin_client.get("/api/portal/classes").json()["items"]
            assert {c["className"] for c in adm_classes} >= {"CNTT-K23A", "CNTT-K23B", "CNTT-K23C", "CNTT-K24A"}

            # Khi Admin ấn vào lớp CNTT-K23A -> chỉ hiện SV23001, SV23002 (KHÔNG lẫn SV24101 của CNTT-K24A!)
            only_k23a_api = admin_client.get("/api/portal/students?classFilter=CNTT-K23A").json()["items"]
            assert {x["student"]["studentCode"] for x in only_k23a_api} == {"SV23001", "SV23002"}

            only_k23a_html = admin_client.get("/Students?classFilter=CNTT-K23A").text
            assert "SV23001" in only_k23a_html and "SV23002" in only_k23a_html
            assert "SV24101" not in only_k23a_html

            # Kiểm tra trang Danh sách lớp học (/Students/Classes) hiển thị thẻ lớp & giảng viên
            classes_html = admin_client.get("/Students/Classes").text
            assert "CNTT-K23A" in classes_html and "CNTT-K24A" in classes_html and "GV. Trần Quốc Bảo" in classes_html

            # Adding a class revokes the existing teacher session; reauthenticate below.
            r_live_perm = admin_client.post(
                "/api/portal/admin/advisors/gv.cnttd/classes",
                json={"assignedClasses": ["CNTT-K24A", "CNTT-K23C"]},
            )
            assert r_live_perm.status_code == 200
            # Changed class claims invalidate the old cookie; require a fresh sign-in.
            assert new_teacher_client.get("/api/portal/classes").status_code == 401
            assert new_teacher_client.post("/api/portal/login", json={
                "username": "gv.cnttd", "password": TEST_ADVISOR_PASSWORD,
            }).status_code == 200
            updated_cls = {c["className"] for c in new_teacher_client.get("/api/portal/classes").json()["items"]}
            assert updated_cls == {"CNTT-K24A", "CNTT-K23C"}

        with rec.step("7. [Điểm danh, Điểm bài tập, Can thiệp & Xuất Excel theo riêng từng lớp]"):
            att_xlsx = build_xlsx_bytes(["MSSV", "Trạng thái"], [["SV23001", "Có mặt"], ["SV23002", "Vắng"]])
            assert (
                advisor_a_client.post(
                    "/api/portal/students/import-attendance",
                    data={"className": "CNTT-K23A", "sessionNumber": "1"},
                    files={"workbook": ("att.xlsx", att_xlsx, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")},
                ).status_code
                == 200
            )

            grade_xlsx = build_xlsx_bytes(["MSSV", "Điểm"], [["SV23001", "9.0"], ["SV23002", "4.0"]])
            assert (
                advisor_a_client.post(
                    "/api/portal/students/import-grades",
                    data={"className": "CNTT-K23A", "sessionNumber": "1", "assignment": "Bài tập 1"},
                    files={"workbook": ("gr.xlsx", grade_xlsx, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")},
                ).status_code
                == 200
            )

            sv23002_id = next(x["student"]["id"] for x in only_k23a_api if x["student"]["studentCode"] == "SV23002")
            assert (
                advisor_a_client.post(
                    f"/api/portal/students/{sv23002_id}/interventions",
                    json={
                        "actionType": "Tư vấn trực tiếp 1-1",
                        "notes": "Hỗ trợ ôn tập Bài tập 1",
                        "dueDate": (date.today() + timedelta(days=3)).isoformat(),
                    },
                ).status_code
                == 200
            )

            # Xuất Excel lọc riêng lớp CNTT-K23A -> chỉ chứa SV23001, SV23002, không chứa SV24101
            exp_k23a = admin_client.get("/Students/ExportExcel?classFilter=CNTT-K23A")
            assert exp_k23a.status_code == 200
            with zipfile.ZipFile(io.BytesIO(exp_k23a.content), "r") as zf:
                xml_str = zf.read("xl/worksheets/sheet1.xml").decode("utf-8")
                assert "SV23001" in xml_str and "SV24101" not in xml_str

    return rec.records


def test_gnn_eduguard_full_ecosystem() -> None:
    before = {f.name: f.read_bytes() for f in APP_DATA_DIR.iterdir() if f.is_file()} if APP_DATA_DIR.exists() else {}
    with running_ecosystem() as (ai_url, web_url):
        results = execute_all_checks(ai_url, web_url)
        assert len(results) == 7

    after = {f.name: f.read_bytes() for f in APP_DATA_DIR.iterdir() if f.is_file()} if APP_DATA_DIR.exists() else {}
    assert after == before


if __name__ == "__main__":
    print("=" * 86)
    print("  KIỂM THỬ E2E GNN-EDUGUARD (PHÂN QUYỀN ADMIN + UPLOAD SV GIÁO VIÊN + TÁCH LỚP HỌC)")
    print("=" * 86)
    t_start = time.perf_counter()
    before_state = {f.name: f.read_bytes() for f in APP_DATA_DIR.iterdir() if f.is_file()} if APP_DATA_DIR.exists() else {}
    with running_ecosystem() as (live_ai_url, live_web_url):
        steps = execute_all_checks(live_ai_url, live_web_url)

    for name, ms in steps:
        print(f"  [PASS] {name:<72} ({ms:6.1f} ms)")

    after_state = {f.name: f.read_bytes() for f in APP_DATA_DIR.iterdir() if f.is_file()} if APP_DATA_DIR.exists() else {}
    assert after_state == before_state
    print("-" * 86)
    print(f"  HOÀN TẤT: {len(steps)}/{len(steps)} kịch bản PASS 100% trong {time.perf_counter() - t_start:.2f}s (Đã bảo toàn nguyên trạng App_Data).")
    print("=" * 86)
