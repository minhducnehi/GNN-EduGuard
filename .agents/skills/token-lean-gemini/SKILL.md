---
name: token-lean-gemini
description: >-
  Tối ưu hóa chi phí token, giảm độ trễ và giữ nguyên chất lượng đầu ra cho cả AI Coding Agent
  (chế độ Caveman/Targeted Read) lẫn Gemini API trong dự án GNN-EduGuard (Rule-First Routing,
  Thinking Budget, Implicit Prefix Caching, RAG Distance Gate và nén Context). Kích hoạt skill này
  khi người dùng yêu cầu tiết kiệm token, giảm quota/429/timeout Gemini, tối ưu prompt, nén RAG,
  hoặc phát triển tính năng AI mới trong ai-service và GNN-EduGuard.
---

# Token-Lean Gemini Skill (Caveman + Gemini API Playbook)

Skill này kết hợp kỷ luật tiết kiệm token của **Caveman (`JuliusBrussee/caveman`)** cho quá trình lập trình của Agent và **Gemini API Optimization** cho hệ thống `GNN-EduGuard`.

---

## Phần A — Kỷ luật tiết kiệm Context cho AI Agent khi làm việc trên Repo

1. **Đọc có mục tiêu (Search First, Slice Read):**
   - Tìm dòng bằng `Select-String` / grep trước; chỉ dùng `read_file` với `StartLine`–`EndLine` (≤ 120 dòng) thay vì đọc cả file lớn (`main.py`, `Details.cshtml`, CSV).
   - Không bao giờ đọc trực tiếp dữ liệu thô lớn (`gnn/data/raw/*.csv`, `chroma.sqlite3`, `.tmp/`, `logs/` đầy đủ).
2. **Gộp thao tác song song (Parallel Tool Batching):**
   - Gom các lệnh đọc/kiểm tra độc lập vào cùng 1 lượt gọi tool để tránh lặp lại lịch sử hội thoại qua nhiều vòng.
3. **Phản hồi mật độ cao (Caveman-Lite Output):**
   - Đi thẳng vào kết quả ở câu đầu tiên; bỏ lời rào đón, xã giao thừa và phần tóm tắt lặp lại.
   - Giữ nguyên tuyệt đối code, đường dẫn file, lệnh CLI, số liệu quy chế (`9 buổi`, `45 tiết`, ngưỡng `80%`) và thông báo lỗi.

---

## Phần B — Quy trình 5 Lớp giảm Token Gemini API trong `GNN-EduGuard`

Khi chỉnh sửa hoặc mở rộng `ai-service/` và `GNN-EduGuard/`, bắt buộc áp dụng theo thứ tự từ rẻ nhất đến đắt nhất:

### Lớp 1: Rule-First Short-Circuit (`0` token)
- Các câu hỏi tra cứu công thức chuyên cần, đếm buổi vắng, lọc danh sách nguy cơ cao, thiếu bài tập hoặc chào hỏi phải xử lý bằng rule/regex trong `ai-service/main.py` trước khi gọi `GeminiAiAgent` hoặc `ObsidianVectorStore.search()`.

### Lớp 2: RAG Distance Gate & Embedding Diet
- Chỉ gọi `GeminiEmbedder` khi câu hỏi thực sự đi vào nhánh LLM/tư vấn quy chế.
- Lọc bỏ các chunk ChromaDB có `distance > 0.45` (kém liên quan) và giới hạn tối đa `n_results=2`, mỗi chunk `≤ 450` ký tự đã cắt khoảng trắng thừa.
- Tận dụng bộ nhớ đệm `_cache` trong `ai-service/rag/embedder.py` cho các truy vấn lặp lại.

### Lớp 3: Nén Payload Hồ sơ & Lớp học (`Input Diet`)
- Không gửi toàn bộ danh sách 200 sinh viên vào `scope_summary` mỗi lượt chat. Chỉ gửi dòng thống kê tổng quan + Top 5–8 sinh viên nguy cơ cao nhất có liên quan câu hỏi.
- Chuẩn hóa hồ sơ sinh viên thành định dạng khóa-giá trị ngắn gọn, bỏ các trường rỗng/mặc định.

### Lớp 4: Cấu trúc Prompt chuẩn Implicit Caching của Gemini
- Giữ `systemInstruction` **tĩnh 100%** (không chèn tên người dùng, giờ hệ thống hay số liệu động vào `systemInstruction`) để tận dụng cơ chế **Implicit Prefix Caching** của Gemini.
- Đặt dữ liệu theo thứ tự: `[Tài liệu RAG tĩnh/bán tĩnh] -> [Hồ sơ/Thống kê lớp] -> [Câu hỏi cuối cùng]`.

### Lớp 5: Kiểm soát `thinkingConfig` & `maxOutputTokens` (`Output Diet`)
- Trên dòng model Gemini Flash có suy luận (`gemini-3.6-flash`), token suy luận (`thought`) được tính vào chi phí & thời gian sinh output.
- Đặt `thinkingConfig: {"thinkingBudget": 0}` (hoặc `≤ 128` cho ca tư vấn chi tiết) và giới hạn `maxOutputTokens` ở mức an toàn cho tiếng Việt (`1024` cho `concise`, `1536` cho tư vấn đầy đủ để tránh chạm `MAX_TOKENS` làm kích hoạt fallback) thay vì để `4096`–`8192`.

> Đọc mẫu triển khai chi tiết gắn với từng file của dự án tại [EduGuard Gemini Playbook](./references/eduguard-gemini-playbook.md) khi bắt tay vào sửa code.

---

## Bước Xác minh Bắt buộc (Validation)

1. Chạy kiểm thử đơn vị đảm bảo không rò rỉ `thought` token hoặc làm hỏng fallback:
   `.\ai-service\.venv\Scripts\python.exe -m pytest .\ai-service\tests\test_gemini_agent.py .\ai-service\tests\test_gemini_embeddings.py .\ai-service\tests\test_api.py -q`
2. Kiểm tra câu trả lời tư vấn vẫn giữ đủ 3 yếu tố sư phạm: đúng số liệu chuyên cần (`8/9 buổi ≥ 80%`), đúng tiến độ bài tập, và có hành động cụ thể dễ thực hiện.
