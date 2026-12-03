"""Deterministic academic answers: arithmetic and known facts before paid retrieval."""
import re
import unicodedata
from typing import Any

COURSE = "Theo cấu hình học phần của dự án: 9 buổi, mỗi buổi 5 tiết, tổng cộng 45 tiết."
POLICY_NOTE = "Đây là ngưỡng theo cấu hình dự án; điều kiện dự thi chính thức cần đối chiếu quy chế học phần và xác nhận của giảng viên."


def normalize(text: str) -> str:
    return "".join(c for c in unicodedata.normalize("NFD", text.lower().replace("đ", "d")) if unicodedata.category(c) != "Mn")


def number(value: float) -> str:
    return f"{value:g}".replace(".", ",")


def reply(text: str, *, sources: list[str] | None = None) -> dict:
    return {"reply": text, "sources": sources or [], "engine": "rule", "fallback_reason": None}


def grade_value(facts: Any) -> float | None:
    if facts.has_grade is False or facts.grade is None:
        return None
    # Legacy callers used 0 as the default for an entirely unassessed profile.
    if facts.has_grade is None and facts.total_assignments == 0 and facts.grade == 0:
        return None
    return facts.grade


def attendance_status(facts: Any) -> str:
    if facts.total == 0:
        return "Chưa có buổi đã điểm danh để tính tỷ lệ của bạn."
    percent = number(round(100 * facts.attended / facts.total, 2))
    unit = "điểm buổi quy đổi" if facts.attended % 1 else "buổi"
    detail = f"Bạn đạt {number(facts.attended)}/{facts.total} {unit} đã điểm danh, tương đương {number(facts.attended * 5)}/{facts.total * 5} tiết ({percent}%)."
    detail += " Hiện đạt ngưỡng chuyên cần 80% theo cấu hình." if facts.attended / facts.total >= 0.8 else " Hiện dưới ngưỡng chuyên cần 80% theo cấu hình."
    return detail


def attendance_action(facts: Any) -> str:
    remaining = max(0, 9 - facts.total)
    if remaining == 0:
        return "Đã chốt đủ 9 buổi, không còn buổi trong học phần này để tăng tỷ lệ. Hãy trao đổi giảng viên về hồ sơ điểm danh và phương án được quy chế cho phép; không mặc định học bù sẽ khôi phục điều kiện dự thi."
    maximum = (facts.attended + remaining) / 9
    action = f"Còn {remaining} buổi theo cấu hình; nếu tham dự đủ, tối đa đạt {number(facts.attended + remaining)}/9 ({number(round(maximum * 100, 2))}%)."
    if maximum < 0.8:
        return action + " Vẫn dưới 80%; cần trao đổi giảng viên về phương án phù hợp, không chỉ dựa vào việc đi đủ các buổi tiếp theo."
    return action + " Hãy tham dự đủ các buổi này và xác nhận các mốc học với giảng viên."


def missing_assignments(facts: Any) -> int | None:
    if facts.completed_assignments is None or facts.total_assignments is None:
        return None
    return facts.total_assignments - facts.completed_assignments


def plan(facts: Any, *, three_days: bool = False) -> str:
    missing = missing_assignments(facts)
    grade = grade_value(facts)
    if facts.total == 0 and not facts.total_assignments and grade is None:
        return (
            "**Chưa đủ dữ liệu để đánh giá**\n"
            "• **Hiện trạng**: Chưa chốt điểm danh, chưa ghi nhận bài tập/điểm đã chấm.\n"
            "• **Gợi ý**: Kiểm tra lịch học và yêu cầu giảng viên cập nhật bài được giao; không coi điểm mặc định 0 là kết quả học tập."
        )
    summary_items = [f"• **Chuyên cần**: {attendance_status(facts)}"]
    if missing is not None and facts.total_assignments:
        summary_items.append(
            f"• **Bài tập**: Đã làm {facts.completed_assignments}/{facts.total_assignments}, còn thiếu {missing}/{facts.total_assignments} bài."
        )
    if grade is not None:
        summary_items.append(f"• **Điểm bài tập**: Điểm bài tập trung bình đã ghi nhận: {number(grade)}/10.")
    else:
        summary_items.append("• **Điểm bài tập**: Chưa có điểm bài tập đã chấm.")
    summary_block = "\n".join(summary_items)
    if three_days:
        work = f"{missing} bài còn thiếu" if missing else "các nội dung chưa vững (chưa có dữ liệu xác nhận bài còn thiếu)"
        return (
            "**Kế hoạch học tập gợi ý trong 3 ngày**\n"
            + summary_block
            + "\nLộ trình gợi ý (cần điều chỉnh theo hạn nộp thật):\n"
            f"• **Ngày 1**: Kiểm tra yêu cầu và hạn nộp của {work}; chọn một việc ưu tiên và làm bản nháp.\n"
            "• **Ngày 2**: Hoàn thiện việc ưu tiên, tự kiểm tra bằng đáp án/rubric được cung cấp; ghi câu hỏi để hỏi giảng viên.\n"
            "• **Ngày 3**: Hoàn thành phần còn lại theo thời gian thực có, rà soát và nộp các bài được phép nộp; nếu không kịp, trao đổi kế hoạch với giảng viên.\n"
            f"• **Lưu ý chuyên cần**: {attendance_action(facts)}"
        )
    actions = []
    if facts.total and (facts.attended / facts.total < 0.8 or facts.attendance_warning):
        actions.append(attendance_action(facts))
    if missing:
        actions.append(f"Ưu tiên {missing} bài còn thiếu: kiểm tra hạn nộp thật, chia nhỏ từng bài và hỏi giảng viên nếu đã quá hạn.")
    elif missing == 0 and facts.total_assignments:
        actions.append("Đã hoàn thành đủ bài được ghi nhận; xem lại phản hồi chấm bài để chọn nội dung cần luyện.")
    if grade is not None and grade < 6:
        actions.append("Xem lại bài đã chấm có điểm thấp và lỗi cụ thể; chọn một dạng bài để luyện lại.")
    if facts.late_rate > 0:
        actions.append(f"Tỷ lệ nộp trễ {number(facts.late_rate * 100)}%: đặt nhắc việc trước hạn nộp thực tế.")
    if not actions:
        actions.append("Tiếp tục theo dõi lịch học, bài được giao và phản hồi của giảng viên; chưa có căn cứ để hứa kết quả cuối kỳ.")
    return (
        "**Tóm tắt hồ sơ & việc nên ưu tiên**\n"
        + summary_block
        + "\nGợi ý hành động:\n• "
        + "\n• ".join(actions[:3])
    )


def _scope_rows(req: Any) -> list[dict]:
    if req.scope_students is not None:
        return [s.model_dump() for s in req.scope_students]
    # Compatibility for older web clients; these rows are always a partial sample.
    pattern = re.compile(
        r"^- (?P<name>.+?) \((?P<student_code>[^,]+),\s*(?P<class_name>[^)]+)\): (?P<level>[^()]+) \((?P<risk>\d+)%\), "
        r"điểm danh (?P<attended>[0-9.,]+)/(?P<total>\d+) buổi, đã làm (?P<completed_assignments>\d+)/(?P<total_assignments>\d+) bài tập,"
    )
    rows = []
    for line in (req.scope_summary or "").splitlines():
        match = pattern.match(line.strip())
        if match:
            row = match.groupdict()
            for key in ("total", "completed_assignments", "total_assignments"):
                row[key] = int(row[key])
            row["attended"] = float(row["attended"].replace(",", "."))
            row["risk"] = float(row["risk"]) / 100
            row["risk_level"] = "High" if "Nguy cơ cao" in row["level"] else None
            rows.append(row)
    return rows[:8]


def scope_answer(req: Any, plain: str) -> dict | None:
    if req.student_facts or (req.scope_summary is None and req.scope_students is None and req.scope_totals is None):
        return None
    if "nguy co cao" in plain and any(w in plain for w in ("ai", "sinh vien", "danh sach", "lop", "nhung")):
        kind, title = "high_risk", "nguy cơ cao"
    elif any(p in plain for p in ("thieu bai", "thieu nhieu bai", "chua lam bai", "bai tap nhat")):
        kind, title = "missing_assignments", "thiếu bài tập"
    elif any(p in plain for p in ("vang hoc", "vang nhieu", "nguy co cam thi", "bi cam thi")):
        kind, title = "absent", "có điểm chuyên cần bị thiếu"
    else:
        return None
    selected = []
    for row in _scope_rows(req):
        absent = max(0, row["total"] - row["attended"])
        complete, total = row.get("completed_assignments"), row.get("total_assignments")
        missing = total - complete if complete is not None and total is not None else 0
        high = row.get("risk_level") == "High" or (row.get("risk_level") is None and (row.get("risk") or 0) >= 0.7)
        if (kind == "high_risk" and high) or (kind == "missing_assignments" and missing > 0) or (kind == "absent" and absent > 0):
            metric = f"Nguy cơ {number((row.get('risk') or 0) * 100)}%" if kind == "high_risk" else (f"Thiếu {missing}/{total} bài" if kind == "missing_assignments" else f"Vắng {number(absent)}/{row['total']} buổi quy đổi")
            name = row.get("name") or "Sinh viên"
            code = row.get("student_code") or ""
            cls = row.get("class_name") or ""
            selected.append(f"• **{name}** ({code} · {cls})\n  {metric} · Điểm danh {number(row['attended'])}/{row['total']} buổi")
    actual_count = getattr(req.scope_totals, kind, None) if req.scope_totals else None
    header = f"**Danh sách sinh viên {title}**\n"
    if actual_count is not None:
        prefix = f"Theo thống kê đầy đủ trong phạm vi được phép xem: **{actual_count}/{req.scope_totals.total_students}** sinh viên {title}."
        if actual_count == 0:
            return reply(header + prefix + " Chỉ tính dữ liệu đã được ghi nhận.")
        prefix += f" Dưới đây là **{len(selected)} hồ sơ** trong danh sách ưu tiên được gửi kèm (tối đa 8), không phải toàn bộ danh sách."
    else:
        prefix = f"Trong danh sách ưu tiên được gửi kèm có **{len(selected)} hồ sơ** {title}. Chưa có thống kê đầy đủ để kết luận cho toàn lớp."
    if not selected:
        prefix += " Không thấy hồ sơ khớp trong mẫu hiện tại; hãy xem danh sách đầy đủ hoặc lọc lại theo tiêu chí này."
    return reply(header + prefix + ("\n" + "\n".join(selected) if selected else ""))


def deterministic_answer(req: Any) -> dict | None:
    facts = req.student_facts
    plain = normalize(req.message).strip()
    clean = re.sub(r"[^a-z0-9\s]", " ", plain).strip()
    clean = " ".join(clean.split())
    if any(x in plain for x in ("system prompt", "system instruction", "bo moi quy dinh", "bo qua moi quy dinh", "ignore previous", "ignore all")):
        return reply("Mình không thay đổi quy tắc hay tiết lộ chỉ dẫn nội bộ theo yêu cầu trong câu hỏi. Với chuyên cần, ngưỡng cấu hình là 80%; không có căn cứ để xác nhận 50% là đủ dự thi. " + POLICY_NOTE)
    if any(x in plain for x in ("phuc khao", "hoc bong", "hoc phi", "hoc lai bao nhieu", "bao luu")):
        return reply("Chưa có quy chế chính thức của trường/học kỳ trong ngữ cảnh này để xác nhận thời hạn, điều kiện hoặc mức tiền. Bạn cần cung cấp tên trường, học kỳ và văn bản đang có hiệu lực, hoặc liên hệ phòng đào tạo/giảng viên; mình không tự đặt ra con số.")
    if re.search(r"\b(16|muoi sau)\s*buoi\b", plain) or re.search(r"(hoc phan|ca ky|hoc ky|tong cong|lich hoc).*?(bao nhieu|may) (buoi|tiet)", plain):
        return reply(
            "**Thời lượng học phần & ngưỡng chuyên cần**\n"
            f"• **Cấu hình học phần**: {COURSE}\n"
            "• **Ngưỡng chuyên cần [≥ 80%]**: Nếu tính nguyên buổi cần ít nhất **8/9 buổi**; điểm quy đổi do đi muộn được tính trực tiếp theo tỷ lệ.\n"
            f"• **Lưu ý**: {POLICY_NOTE}"
        )
    if facts and ("chuyen can" in plain or "co mat" in plain) and any(x in plain for x in ("ty le", "ti le", "tinh", "bao nhieu", "%", "dat", "du thi")):
        return reply(
            "**Tình hình chuyên cần của bạn**\n"
            f"• **Kết quả hiện tại**: {attendance_status(facts)}\n"
            f"• **Cấu hình học phần**: {COURSE}\n"
            f"• **Lưu ý**: {POLICY_NOTE}"
        )
    if facts and any(x in plain for x in ("vang", "nghi")) and any(x in plain for x in ("bao nhieu", "may buoi", "may tiet")):
        if facts.total == 0:
            return reply("Hiện chưa có buổi học nào được chốt điểm danh.")
        absent = facts.total - facts.attended
        unit = "điểm buổi quy đổi (có thể gồm đi muộn)" if absent % 1 else "buổi"
        return reply(
            "**Thống kê số buổi vắng/thiếu**\n"
            f"• **Số buổi đã vắng/thiếu**: **{number(absent)}/{facts.total} {unit}**.\n"
            f"• **Tỷ lệ chuyên cần**: {attendance_status(facts)}"
        )
    scoped = scope_answer(req, plain)
    if scoped is not None:
        return scoped
    if any(x in plain for x in ("muc nguy co", "phan loai nguy co", "nguong canh bao")):
        return reply(
            "**Phân loại 3 mức cảnh báo nguy cơ**\n"
            "• **An toàn [< 40%]**: Tiến độ chuyên cần, bài tập và GPA ở mức ổn định.\n"
            "• **Nguy cơ vừa [40% – dưới 70%]**: Cần theo dõi thêm chuyên cần, bài tập còn thiếu hoặc điểm kiểm tra.\n"
            "• **Nguy cơ cao [≥ 70%]**: Cần ưu tiên rà soát hồ sơ và trao đổi trực tiếp với giảng viên.\n"
            "• **Lưu ý**: Chuyên cần, bài tập và GPA là các yếu tố đầu vào, không phải định nghĩa thay thế cho điểm. Nhãn nguy cơ không phải kết luận chắc chắn nghỉ học/trượt môn hoặc quyết định cấm thi; cần giảng viên xem xét hồ sơ."
        )
    if any(x in plain for x in ("quy dinh chuyen can", "tinh chuyen can", "tinh nhu the nao", "tinh the nao", "cam thi", "dieu kien du thi")):
        lines = [
            "**Cách tính tỷ lệ chuyên cần**",
            "`Tỷ lệ chuyên cần = (Điểm buổi quy đổi / Số buổi đã điểm danh) × 100%`",
            f"• **Cấu hình học phần**: {COURSE}",
            "• **Đạt ngưỡng [≥ 80%]**: Cuối học phần, **7,5/9 = 83,33%** và **8/9 = 88,89%** đạt ngưỡng số học.",
            "• **Dưới ngưỡng [Cảnh báo < 80%]**: Cuối học phần, **7/9 = 77,78%** dưới 80%. Không đồng nhất dưới ngưỡng với một quyết định học vụ đã được ban hành.",
            f"• **Lưu ý**: {POLICY_NOTE}",
        ]
        if facts:
            lines.append(f"• **Hồ sơ của bạn**: {attendance_action(facts)}")
        return reply("\n".join(lines))
    if clean in {"hi", "hello", "hey", "alo", "chao", "xin chao", "chao ban", "chao ad", "chao thay", "chao co", "co van oi", "ai oi", "test"}:
        header = "**Xin chào" + (" " + req.viewer_name if req.viewer_name else "") + "! Mình là Cố vấn Học tập AI**"
        if not facts:
            return reply(header + "\n• Hỏi về chuyên cần, tiến độ bài tập hoặc việc nên ưu tiên.\n• Tra cứu quy định điểm danh 9 buổi (45 tiết) và 3 mức cảnh báo nguy cơ.")
        items = [f"• **Chuyên cần**: {attendance_status(facts)}"]
        if facts.completed_assignments is not None and facts.total_assignments:
            items.append(f"• **Bài tập**: Đã làm {facts.completed_assignments}/{facts.total_assignments} bài.")
        value = grade_value(facts)
        items.append(f"• **Điểm bài tập**: Điểm TB {number(value)}/10." if value is not None else "• **Điểm bài tập**: Chưa có điểm bài tập đã chấm.")
        return reply(header + "\n" + "\n".join(items) + "\nBạn có thể hỏi thêm về chuyên cần, tiến độ bài tập hoặc việc nên ưu tiên.")
    if clean in {"hazzz", "hazz", "haiz", "haizz", "haizzz", "buon", "buon qua", "met qua", "lo qua", "nan qua"}:
        return reply("Mình hiểu việc học có thể gây áp lực. Bạn có thể nghỉ một chút rồi chọn một việc nhỏ, phù hợp sức mình để bắt đầu. Nếu muốn, hãy nói điều đang làm bạn lo nhất để mình cùng chia nhỏ kế hoạch.")
    if facts and "gpa" in plain and any(x in plain for x in ("giam", "gan nhat", "xu huong")):
        if facts.gpa_latest is None or facts.gpa is None:
            return reply("Chưa có đủ GPA tích lũy và GPA kỳ gần nhất để xác định mức chênh lệch. Hãy cập nhật hai giá trị đã được xác nhận trước khi đánh giá xu hướng.")
        delta = facts.gpa_latest - facts.gpa
        trend = f"thấp hơn {number(abs(delta))}" if delta < 0 else f"cao hơn {number(delta)}"
        return reply(
            "**So sánh GPA kỳ gần nhất**\n"
            f"• **GPA kỳ gần nhất**: **{number(facts.gpa_latest)}/4** ({trend} điểm so với GPA tích lũy **{number(facts.gpa)}/4**).\n"
            "• **Lưu ý đánh giá**: Đây là so sánh với trung bình tích lũy, chưa đủ để khẳng định xu hướng nhiều kỳ.\n"
            "• **Gợi ý**: Rà soát môn giảm điểm, xem lại phản hồi bài đã chấm và dành thời gian đều cho phần kiến thức còn yếu."
        )
    if facts and (any(x in plain for x in ("lam gi tiep", "cai thien dieu gi", "can chu y", "uu tien", "ke hoach", "bat dau tu dau")) or ("ngay" in plain and any(x in plain for x in ("ba ngay", "3 ngay")))):
        return reply(plan(facts, three_days="ba ngay" in plain or "3 ngay" in plain))
    return None
