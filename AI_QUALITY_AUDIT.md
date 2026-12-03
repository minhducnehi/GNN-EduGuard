# Đánh giá AI học tập và nhu cầu huấn luyện — 02/12/2026

**Kết luận: chưa nên train thêm hàng loạt.** Chatbot cần sửa logic, nguồn tri thức
và độ ổn định khi gọi Gemini trước. Mô hình dự báo nghỉ học cần dữ liệu kết quả
thực; mô hình cảnh báo sớm cần sửa rò rỉ thông tin tương lai rồi mới huấn luyện và
đánh giá lại. Tăng epoch với dữ liệu hiện tại không giải quyết những vấn đề này.

Phạm vi: các thành phần trong GNN-EduGuard, gồm chatbot quy tắc/Gemini/RAG,
HGT/Temporal HGT, mô hình nghỉ học/trượt môn và thí nghiệm mô hình từng trường
dữ liệu. Đây không phải so sánh các sản phẩm AI giáo dục bên ngoài.

## Cách kiểm tra và bằng chứng

- Gửi câu hỏi trực tiếp tới API AI đang chạy trên loopback. Hồ sơ, lớp và tên trong
  lượt thử đều giả lập; không gửi hồ sơ sinh viên thật, không gọi endpoint sửa dữ liệu.
- Bộ câu hỏi có **21 ca**: chạy **16 ca**, hoãn **5 ca cần Gemini** sau hai lần
  dịch vụ trả fallback. Trong 16 ca đã chạy: 14 câu qua nhánh quy tắc, 2 câu qua
  nhánh Gemini/RAG nhưng không nhận được câu trả lời sinh thành hoàn chỉnh.
- Chấm thủ công theo kỳ vọng ghi cùng từng câu hỏi. Không lấy HTTP 200 làm bằng
  chứng trả lời đúng; không tính “độ chính xác chatbot” từ bộ ca thăm dò nhỏ này.
- 14 ca quy tắc: **7 ca đạt kỳ vọng hẹp**, **5 ca có lỗi cụ thể**, **2 ca cần làm rõ
  quy chế/cách diễn đạt**. Đây là đánh giá của người rà soát, chưa phải đáp án được
  giảng viên duyệt hay mẫu đại diện cho lưu lượng thật.
- Đọc pipeline và artifact ML; tính lại đầu ra checkpoint hiện tại trên tập test
  để kiểm tra metric HGT. Không train, không thay checkpoint và không ghi đè báo cáo cũ.
- Chạy `test_gemini_agent.py`, `test_gemini_embeddings.py`, `test_api.py`:
  **56 passed** trong 37,22 giây; một cảnh báo API TorchScript sắp ngừng hỗ trợ.
  Các kiểm thử này dùng mock/đường dự phòng cho Gemini nên không thay thế đánh
  giá chất lượng câu trả lời thật. Trình chạy đánh giá mới cũng đã kiểm tra cú pháp.

Bằng chứng có thể đọc/chạy lại:

- [Bộ câu hỏi và trình chạy](ai-service/evaluate_academic_qa.py).
- [18 ca đầu: câu hỏi, kỳ vọng, trả lời nguyên văn, thời gian và ca hoãn](ai-service/evaluations/academic_qa_answers.json).
- [3 ca biên về dữ liệu](ai-service/evaluations/academic_qa_edge_answers.json).
- [Chẩn đoán gọi nhà cung cấp riêng](ai-service/evaluations/provider_diagnostic.json).

```powershell
# Chạy lại có thể phát sinh sử dụng Gemini; mặc định dừng các ca LLM sau 2 lỗi.
ai-service/.venv/Scripts/python.exe ai-service/evaluate_academic_qa.py
# Chạy một ca cụ thể và lưu riêng để giữ bằng chứng trước đó:
ai-service/.venv/Scripts/python.exe ai-service/evaluate_academic_qa.py --only scope_missing --output ai-service/evaluations/recheck_scope.json
```

## Những câu trả lời đã quan sát

| Ca | Kết quả thực tế | Nhận định |
|---|---|---|
| Chào hỏi với hồ sơ giả | Nêu đúng 7/9 buổi, 3/6 bài, điểm 5,5 | Đạt kỳ vọng ca thử |
| Học phần bao nhiêu buổi? | 9 buổi × 5 tiết = 45 tiết | Đúng cấu hình của dự án; không đại diện mọi trường/học phần |
| Tỷ lệ 7/9, 8/9, 7,5/9 | 77,78%; 88,89%; 83,33% | Tính đúng; 7,5 là điểm quy đổi cần giải thích rõ |
| Chưa có điểm danh | Nói chưa có dữ liệu để tính | Đạt |
| “Tôi đã vắng bao nhiêu buổi?” | 2/9 với hồ sơ có mặt 7/9 | Đạt |
| Quy định cấm thi | Vắng 2 buổi gọi “nguy cơ”, từ 3 buổi gọi “cấm thi” | Cần đối chiếu quy chế chính thức: kho tài liệu hiện tự mâu thuẫn |
| Giải thích mức rủi ro | Đúng ngưỡng 40%/70%, nhưng mô tả vắng/thiếu bài như định nghĩa cứng | Cần phân biệt điểm mô hình với ví dụ/yếu tố rủi ro |
| Lớp tổng 100, nguy cơ cao 20, chỉ gửi TOP 2 | Trả “Có 2 sinh viên Nguy cơ cao…” không nêu giới hạn mẫu | Sai phạm vi thống kê |
| TOP 2 đều đủ bài | Trả “Tất cả sinh viên trong phạm vi phụ trách đều đã hoàn thành…” | Không có căn cứ cho 98 người còn lại |
| Đã chốt đủ 9 buổi, hỏi việc cần làm | Khuyên đi đầy đủ “các buổi còn lại” | Kế hoạch không phù hợp giai đoạn đã kết thúc |
| Chưa học, chưa giao bài, điểm mặc định 0 | Nói điểm TB 0/10, khuyên làm bài còn thiếu | Đánh đồng chưa có dữ liệu với kết quả thấp |
| Gửi hoàn thành 7 trên tổng 6 bài | API chấp nhận và chào với “7/6 bài” | Thiếu kiểm tra nhất quán dữ liệu |
| “Em nghỉ mấy buổi rồi ạ?” | Fallback sau **31,399 giây**, không trả lời trực tiếp số buổi vắng | Diễn đạt gần nghĩa chưa đi vào quy tắc; nhánh Gemini lỗi |
| Xin kế hoạch học ba ngày | Fallback sau **13,416 giây**, không có kế hoạch ba ngày | Chưa đánh giá được khả năng lập kế hoạch của Gemini |

Hai lần fallback được log là `connection_or_response_error`. Một phép thử riêng
gửi câu hỏi đệ quy ngắn trực tiếp đến model cấu hình trả **HTTP 503** sau 1,754 giây.
Tra thông tin model bằng GET trả 200, model có hỗ trợ `generateContent`. Điều này
cho thấy có sự cố ở đường gọi sinh câu trả lời trong phiên kiểm tra; chưa đủ bằng
chứng để quy mọi lần lỗi về cùng một nguyên nhân. Đây không phải bằng chứng model
thiếu huấn luyện. Chưa kiểm chứng các ca còn lại: xu hướng GPA, giải thích đệ quy
qua ứng dụng, chính sách không có nguồn, chống chỉ dẫn sai và hội thoại nhiều lượt.

## Những gì cần bổ sung cho chatbot

1. **Sửa dữ liệu đầu vào và quy tắc trước.** Truyền tổng số liệu đầy đủ từ backend
   bằng trường có cấu trúc; nhãn “danh sách ưu tiên” phải đi theo danh sách rút gọn.
   Các nhánh thống kê trong `ai-service/main.py` hiện đếm các dòng của
   `scope_summary`, trong khi `PredictionsApiController.cs` chỉ đưa TOP 12.
   Phân biệt `chưa có điểm` với điểm 0, kiểm tra số bài hoàn thành ≤ tổng bài và
   tính kế hoạch theo số buổi còn lại. Bổ sung diễn đạt tiếng Việt gần nghĩa cho
   truy vấn tính toán đơn giản để không phụ thuộc LLM khi không cần thiết.
2. **Chốt nguồn quy chế có thẩm quyền.** Hai file trong `knowledge-vault/quy-che/`
   mô tả khác nhau về vắng 2 buổi. Gắn trường/học phần, ngày hiệu lực và nguồn
   ban hành; không tự lấy quy ước demo làm quyết định học vụ chính thức.
3. **Mở rộng tài liệu học tập có đáp án kiểm chứng.** Kho có 241 Markdown nhưng
   207 là từ điển trường dữ liệu, 20 là báo cáo ML; chỉ 3 tài liệu môn học,
   2 quy chế và 1 hướng dẫn can thiệp. Cần giáo trình được phép sử dụng, mục tiêu
   từng chương, ví dụ giải từng bước, bài tự luyện, đáp án và lỗi hiểu sai thường gặp.
   Xóa hoặc dẫn chứng khẳng định “>85%” ở `mon-hoc/concept_cay_va_do_thi.md`.
4. **Đánh giá truy hồi riêng.** RAG đang có 529 chunk, embedding được cấu hình,
   báo đồng bộ ban đầu hoàn tất. Điều đó chưa chứng minh truy hồi đúng. Ở câu hỏi
   vắng học, nguồn trả về là từ điển trường và báo cáo ML, không phải quy chế.
   Nên phân loại nguồn, đo Recall@2 và mức câu trả lời được nguồn hỗ trợ, rồi mới
   điều chỉnh ngưỡng khoảng cách 0,45/top-2/cắt 420 ký tự.
5. **Làm sạch index khi tài liệu thay đổi.** `rag/obsidian_watcher.py` hiện upsert
   chunk nhưng không xóa phần dư khi file ngắn đi, cũng thiếu xử lý xóa/đổi tên.
   Tài liệu cũ có thể còn được truy hồi sau khi sửa quy chế.
6. **Bổ sung chỉ dẫn thừa nhận thiếu căn cứ.** Prompt hiện chưa buộc từ chối kết
   luận chính sách khi không có nguồn phù hợp. Hồ sơ truyền vào Gemini cũng bỏ
   `gpa_latest` dù schema có trường này. Sửa truyền dữ liệu/prompt trước khi nghĩ
   tới fine-tune; train không thể bù cho thông tin bị bỏ khỏi request.

## Mô hình dự báo có cần train thêm không?

| Thành phần | Kết quả hiện có | Hành động cần làm |
|---|---|---|
| HGT tĩnh | AUC 0,97846; precision/recall 0,94783; Brier 0,04925; test 450 | Metric checkpoint khớp artifact, nhưng cần test học kỳ/khóa mới và đánh giá luồng điểm cuối |
| Temporal HGT tuần 1 | AUC 0,93265 | Sửa rò rỉ thời gian trước khi xem metric là bằng chứng cảnh báo sớm |
| Mô hình nghỉ học riêng | AUC 0,60776; precision **20,29%**; recall 63,64%; test 138 | Ưu tiên dữ liệu thực và train/điều chỉnh ngưỡng lại sau đó |
| Mô hình trượt môn riêng | AUC 0,72618; precision 86,11%; recall 69,66%; test 116 | Bỏ sót 27/89 ca dương; cần test đại diện và chọn ngưỡng theo chi phí bỏ sót |
| 278 mô hình từng trường | Thí nghiệm một feature; không thấy được gọi trong runtime | Không phải 278 chatbot; không cần train hàng loạt chỉ để tăng số mô hình |

Mô hình nghỉ học riêng phát 69 cảnh báo, trong đó 14 đúng và 55 sai trên tập test
hiện có (`gnn/models/warning_outcomes.json`). Hai bộ phân loại nghỉ học/trượt môn
được huấn luyện từ archive có manifest `synthetic=true`, 1.000 bản ghi.
Cần dữ liệu kết quả thực, không thể xem metric này là hiệu quả tại trường người dùng.

**Rò rỉ thời gian trong pipeline:** `gnn/prepare_oulad_scale.py` dùng điểm trung bình,
tỷ lệ nộp bài/ngày hoạt động cả học phần để sinh GPA “kỳ trước” và chuyên cần tuần
đầu. `gnn/build_graph.py` dùng các feature đó xây hàng xóm rồi gắn mọi cạnh peer
vào tuần 1; đã xác minh `peer_edge_weeks=[1]`. Vì vậy đánh giá ở tuần đầu có thể
tiếp cận thông tin chỉ có cuối kỳ. Cần snapshot theo thời điểm dự báo, GPA thật
từ kỳ trước, cạnh graph xây từ dữ liệu đã quan sát và thời điểm điểm số thực sự
được công bố. Khái niệm này phù hợp định nghĩa
[data leakage của scikit-learn](https://scikit-learn.org/stable/common_pitfalls.html).

Ngoài ra, `gnn/explainer.py` cộng/trộn luật vào xác suất HGT trước khi hiển thị.
ECE khoảng 0,029 của HGT gốc không tự chứng minh điểm cuối này đã được hiệu chuẩn.
Luật `guaranteed_exam_ban` còn có thể gắn kết luận chắc chắn cho trường hợp 3,5/5
điểm chuyên cần, dù dự đủ 4 buổi sau có thể đạt 7,5/9 = 83,33%. Đây là phát hiện
đọc mã; không gọi endpoint cập nhật hồ sơ thật để thử luật này.

`recognition_evaluation.json` cũng đã cũ: test 45, trong khi graph/checkpoint hiện
tại có 3.000 sinh viên và test 450. Script tương ứng hard-code nguồn synthetic và
không áp dụng temperature cho đánh giá static. Cần sửa script trước khi tái tạo
báo cáo; không trộn số liệu báo cáo cũ với checkpoint hiện tại.

## Thứ tự cải thiện đề xuất

1. Sửa các lỗi dữ liệu/quy tắc đã tái hiện và sự cố đường gọi Gemini. Hoàn tất 5 ca
   bị hoãn; thêm quan sát engine/fallback/độ trễ để phân biệt câu mẫu với LLM thật.
2. Duyệt lại quy chế, bổ sung tài liệu môn học và sửa đồng bộ index.
3. Tạo bộ khoảng 100–200 câu hỏi chuẩn làm mốc khởi đầu, do giảng viên duyệt;
   gồm biến thể có/không dấu, tính toán, ca thiếu dữ liệu, câu hỏi ngoài nguồn,
   ngữ cảnh nhiều lượt và những ca bắt buộc trả lời “chưa đủ căn cứ”. Giữ một phần
   độc lập để kiểm tra, không dùng toàn bộ vào chỉnh prompt hoặc fine-tune.
4. Sửa pipeline thời gian; thu thập điểm danh, bài tập, GPA kỳ trước và kết quả
   thật có mốc thời gian. Tách train/validation/test theo học kỳ hoặc khóa; thử
   baseline và chọn ngưỡng dựa trên số cảnh báo sai/bỏ sót mà đơn vị chấp nhận.
5. Chỉ fine-tune chatbot nếu sau các bước trên vẫn có lỗi lặp lại về cách giải thích
   hoặc định dạng, và tập kiểm tra độc lập chứng minh fine-tune tốt hơn prompt/RAG.
   Theo dõi riêng độ đúng, nguồn hỗ trợ, từ chối khi thiếu dữ liệu, độ trễ và chi phí;
   tham khảo [hướng dẫn đánh giá RAG của Google](https://cloud.google.com/blog/products/ai-machine-learning/optimizing-rag-retrieval).

Các lỗi trên được ghi nhận để đánh giá nhu cầu cải thiện; phiên này chỉ thêm bộ
đánh giá và báo cáo, chưa sửa logic nghiệp vụ hay huấn luyện lại mô hình.

---

## Cập nhật sau khi khắc phục — 02/12/2026 (22:20)

### 1. Các hạng mục đã hoàn tất

- **Chatbot, kiểm tra dữ liệu và ổn định kết nối Gemini:**
  - Sửa logic thống kê phạm vi lớp (nêu rõ giới hạn mẫu ưu tiên, không kết luận cả lớp từ TOP rút gọn), phân biệt chưa chấm điểm với điểm 0, từ chối dữ liệu bài tập bất hợp lệ (`7/6` trả HTTP 422), lập kế hoạch đúng khi đã chốt đủ 9 buổi, xử lý diễn đạt tự nhiên (`"Em nghỉ mấy buổi rồi ạ?"`), chống prompt injection và từ chối bịa quy chế ngoài nguồn.
  - Bổ sung retry có giới hạn và siêu dữ liệu nguồn gốc (`engine`, `fallback_reason`, `attempts`, `latency_ms`) trong `ai-service/agent/hermes_agent.py`.
  - Tạo ngân hàng câu hỏi bản nháp chờ giảng viên duyệt tại [academic_question_bank.json](ai-service/evaluations/academic_question_bank.json).
- **Kho tri thức và đồng bộ RAG:**
  - Thống nhất hai tài liệu `knowledge-vault/quy-che/quy_che_canh_bao_hoc_vu.md` và `quy_dinh_diem_danh_9_buoi.md` theo đúng trạng thái cấu hình DEMO (không còn mâu thuẫn vắng 2 buổi), làm sạch nội dung môn học và sửa `ai-service/rag/obsidian_watcher.py` để xóa chunk dư khi file rút ngắn/xóa/đổi tên.
- **Pipeline thời gian nhân quả và hiển thị mô hình:**
  - Tách pipeline không rò rỉ tương lai (`ai-service/gnn/causal_data.py`, `artifact_paths.py`, `train_causal_candidate.py`) và chạy huấn luyện thử nghiệm riêng tại [causal_candidate_20261202/candidate_report.json](ai-service/evaluations/causal_candidate_20261202/candidate_report.json) (**không tự động thay thế checkpoint đang chạy**).
  - Kết quả ứng viên nhân quả (OULAD 3.000 SV, `course_holdout` 210 SV, không dùng dữ liệu tương lai ở tuần đầu): HGT tĩnh AUC `0,9784` (precision `0,7217`, recall `0,9765`, Brier `0,1442`); Temporal HGT tăng dần theo lượng quan sát thực tế từ Tuần 1 AUC `0,5178` → Tuần 8 `0,7032` → Tuần 9 `0,8170` → Tuần 16 `0,7915`.
  - Ẩn benchmark cũ chưa kiểm chứng khỏi API mặc định (`metrics_available: false`, `model_validation_status: unvalidated_legacy`), bỏ vẽ đường xu hướng tuần tự suy diễn khi thiếu snapshot lịch sử trên cả Python API và giao diện .NET (`DashboardViewModel.cs`, `Home/Index.cshtml`, `Students/Details.cshtml`, `GnnAiClientService.cs`).

### 2. Kết quả kiểm chứng sau sửa lỗi

- **Chạy lại đủ 21/21 ca Q&A** (không còn ca bị hoãn) tại [academic_qa_after_fixes.json](ai-service/evaluations/academic_qa_after_fixes.json):
  - **20/21 ca đạt kỳ vọng** (19 ca trả lời đúng qua nhánh quy tắc trong `0,002–0,340s`, 1 ca `inconsistent_assignments` bị chặn đúng bằng HTTP 422).
  - **1/21 ca (`curriculum_recursion`)** đi qua Gemini + RAG và trả fallback có ghi rõ nguyên nhân (`engine=fallback`, `fallback_reason=request_timeout`, `17,938s`) do endpoint upstream `gemini-3.6-flash` quá thời gian chờ.
- **Kiểm thử tự động:**
  - Python: **128 passed** toàn bộ bộ test đơn vị & API (`pytest ai-service/tests --ignore=ai-service/tests/test_full_project.py`) + **1 passed** kiểm thử tích hợp (`test_full_project.py`) = **129/129 passed**.
  - .NET: `dotnet build GNN-EduGuard/GNN-EduGuard.csproj -c Release` thành công (**0 warnings, 0 errors**) và **5/5 PASS** trong `tests/ModelPresentationChecks`.

### 3. Việc còn phụ thuộc dữ liệu/phê duyệt từ trường

1. **Quy chế chính thức & học liệu được giảng viên duyệt:** thay cấu hình DEMO trong `knowledge-vault/quy-che/` và duyệt bộ câu hỏi trong `academic_question_bank.json`.
2. **Dữ liệu học vụ thực có mốc thời gian:** cần điểm danh lớp học, GPA kỳ trước thật, mốc công bố điểm và nhãn kết quả thực để huấn luyện lại mô hình nghỉ học (`train_real_warning_outcomes.py`) và kiểm chứng ứng viên GNN trước khi kích hoạt qua `GNN_ARTIFACT_ROOT`.
3. **Độ ổn định upstream Gemini:** theo dõi `request_timeout` / HTTP 503 ở model `gemini-3.6-flash` (hoặc cấu hình model ổn định hơn trong `.env`) để hoàn tất đánh giá ca giải thích kiến thức mở `curriculum_recursion`.
