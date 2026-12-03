# EduGuard Gemini Token Optimization Playbook

Tài liệu tham chiếu chi tiết cho skill `token-lean-gemini`, ánh xạ trực tiếp vào mã nguồn `GNN-EduGuard`.

---

## 1. Tối ưu `generationConfig` & `thinkingConfig` trong `ai-service/agent/hermes_agent.py`

**Vấn đề thường gặp:**
- Để `maxOutputTokens` quá cao (`4096` / `8192`) và không giới hạn `thinkingBudget` trên `gemini-3.6-flash` khiến model sinh hàng ngàn token suy luận ngầm -> tốn quota và dễ bị `ReadTimeout` / `HTTP 503`.

**Mẫu cấu hình chuẩn tiết kiệm 60–80% Output Token:**
```python
payload = {
    "systemInstruction": {"parts": [{"text": system_prompt}]},
    "contents": contents,
    "generationConfig": {
        "maxOutputTokens": 1024 if concise else 1536,
        "temperature": 0.2,
        "thinkingConfig": {
            "thinkingBudget": 0 if concise else 128,
        },
    },
}
```
*Lưu ý:* Kiểm tra tương thích với unit test trong `ai-service/tests/test_gemini_agent.py` (cập nhật assertion `generationConfig` khi áp dụng).

---

## 2. Cổng lọc RAG (`RAG Distance Gate`) trong `ai-service/main.py` & `hermes_agent.py`

**Vấn đề thường gặp:**
- Gọi `vector_store.search(req.message, n_results=2)` cho mọi câu hỏi và nối cứng 2 đoạn 550 ký tự dù câu hỏi không liên quan đến kho Obsidian (`distance` cao).

**Mẫu lọc chuẩn:**
```python
MAX_COSINE_DISTANCE = 0.45  # Cosine distance trong ChromaDB: càng nhỏ càng giống (0.0 = trùng khớp)

raw_docs = vector_store.search(query, n_results=2)
relevant_docs = [d for d in raw_docs if d.get("distance", 1.0) <= MAX_COSINE_DISTANCE]
rag_snippet = "\n---\n".join(
    " ".join(d["content"].split())[:420]
    for d in relevant_docs
)
```

---

## 3. Nén `history` và `scope_summary`

1. **Lịch sử hội thoại (`history`):**
   - Giữ tối đa **4 lượt gần nhất** (`history[-4:]`), mỗi lượt cắt tối đa `400` ký tự thay vì `6` lượt × `800` ký tự khi hội thoại tư vấn ngắn.
2. **Tóm tắt phạm vi lớp học (`PredictionsApiController.cs` -> `scope_summary`):**
   - Khi cố vấn hỏi câu tổng quát, chỉ đính kèm:
     - 1 dòng tổng hợp sĩ số theo 3 mức (`Cao / Vừa / An toàn`).
     - Tối đa **8 sinh viên có `RiskProbability` cao nhất** thay vì gửi toàn bộ danh sách lớp.

---

## 4. Tối ưu Implicit Caching bằng cấu trúc thẻ tĩnh

Đặt toàn bộ quy chuẩn học phần cố định vào `FIXED_ADVISOR_SYSTEM_PROMPT` (không biến đổi giữa các request):
```text
<rules>
Vai trò: Cố vấn Học tập AI hệ thống GNN-EduGuard.
Học phần: 9 buổi × 5 tiết = 45 tiết. Dự thi: chuyên cần ≥ 80% (≥ 8/9 buổi; vắng ≥ 2 buổi = nguy cơ cấm thi).
Mức GNN: An toàn <40%, Vừa 40-69%, Cao ≥70%.
Chỉ dùng dữ liệu kiểm chứng: điểm danh, bài tập đã nộp/tổng bài, điểm TB, trễ hạn, GPA. Không suy diễn click VLE.
Định dạng: 3-5 gạch đầu dòng ngắn gọn, thấu cảm, nêu ngay việc cần làm.
</rules>
```
Nhờ phần tiền tố tĩnh giống hệt nhau giữa mọi request, hạ tầng Gemini tự động áp dụng **Implicit Caching** cho phần đầu prompt.
