---
tags:
  - mon-hoc
  - concept
  - cs201
aliases:
  - Cấu trúc Dữ liệu & Giải thuật CS201
---

# CẤU TRÚC MÔN HỌC & CÂY KHÁI NIỆM (CONCEPTS)

> Thuộc kho tri thức [[README|GNN-EduGuard Knowledge Vault]] — Được sử dụng bởi [[gnn-ai/mo_hinh_gnn_eduguard|Mô hình GNN & GNNExplainer]] để truy vết lỗ hổng kiến thức và gợi ý lộ trình ôn tập trong [[huong-dan-can-thiep/kich_ban_tu_van_sinh_vien_nguy_co|Kịch bản Tư vấn Sinh viên Nguy cơ Cao]].

## Môn học: Cấu trúc Dữ liệu & Giải thuật (CS201)

### 1. Chuẩn đầu ra (Course Learning Outcomes - CLO)
- **CLO1:** Hiểu và phân tích được độ phức tạp thời gian/không gian của thuật toán (Big-O).
- **CLO2:** Vận dụng được các cấu trúc dữ liệu tuyến tính (Array, Linked List, Stack, Queue) dựa trên nền tảng [[mon-hoc/concept_con_tro_de_quy|Con trỏ & Đệ quy]].
- **CLO3:** Cài đặt và thao tác thành thạo trên cấu trúc dữ liệu phi tuyến [[mon-hoc/concept_cay_va_do_thi|Cây Nhị Phân & Đồ Thị (Trees & Graphs)]].

### 2. Cây Khái niệm (Concept Dependency Graph)
- **Khái niệm cơ bản (Level 1):**
  - [[mon-hoc/concept_con_tro_de_quy|Con trỏ, Quản lý bộ nhớ & Đệ quy (Pointers & Recursion)]]
  - Phân tích tiệm cận (Big-O Notation)
- **Khái niệm trung gian (Level 2):**
  - Danh sách liên kết (Singly / Doubly Linked List)
  - Ngăn xếp & Hàng đợi (Stack & Queue)
  - [[mon-hoc/concept_cay_va_do_thi|Cây nhị phân tìm kiếm (BST - Binary Search Tree)]]
- **Khái niệm nâng cao (Level 3):**
  - Cây cân bằng (AVL Tree, Red-Black Tree)
  - [[mon-hoc/concept_cay_va_do_thi|Duyệt đồ thị (BFS, DFS) & Đường đi ngắn nhất (Dijkstra)]]

### 3. Quy luật suy diễn rủi ro trên Đồ thị GNN:
- Nếu sinh viên trượt bài tập về [[mon-hoc/concept_con_tro_de_quy|Pointers & Recursion]] ở buổi 2–3 hoặc vắng học vượt ngưỡng quy định tại [[quy-che/quy_dinh_diem_danh_9_buoi|Quy định Điểm danh 9 Buổi/Học kỳ]], khả năng cao sẽ gặp bế tắc khi học [[mon-hoc/concept_cay_va_do_thi|Trees & Graphs]] từ buổi 6 trở đi. Mô hình [[gnn-ai/mo_hinh_gnn_eduguard|Heterogeneous GNN]] sẽ lan truyền trọng số rủi ro qua cạnh `(Quiz)-[:TESTS]->(Concept)`.

## 4. Lộ trình tự học minh họa có thể kiểm tra
Nội dung dưới đây do dự án biên soạn, chưa được giảng viên duyệt và không thay thế đề cương chính thức. Học theo thứ tự: biến/mảng → con trỏ và danh sách liên kết → stack/queue và đệ quy → cây → đồ thị. Nếu chưa hiểu điều kiện dừng đệ quy, vẽ call stack trước khi tự viết duyệt cây.

Mỗi lượt học nên gồm: đọc một ví dụ nhỏ, tự chạy bằng tay, viết hoặc sửa mã, rồi kiểm tra một ca bình thường và một ca biên. Ví dụ với danh sách, kiểm tra danh sách rỗng; với tìm kiếm, kiểm tra giá trị không tồn tại. Một bài làm sai là dữ liệu để chọn nội dung ôn tập, không chứng minh người học chắc chắn trượt môn.

## 5. Big-O: ví dụ và giới hạn
Vòng lặp `for i in range(n)` có O(n) lượt. Hai vòng lặp lồng nhau đều chạy n lượt có O(n²) lượt. Hai vòng lặp nối tiếp chạy n và n lượt là O(n), không phải O(n²). Big-O mô tả tốc độ tăng khi kích thước đầu vào tăng, không phải số giây chạy chính xác.

Tìm tuyến tính trong mảng chưa sắp xếp xét tối đa n phần tử: O(n). Tìm nhị phân trên mảng đã sắp xếp loại nửa khoảng mỗi bước: O(log n), truy cập giữa mảng O(1). Không áp dụng tìm nhị phân trực tiếp cho mảng chưa sắp xếp rồi khẳng định kết quả đúng.

Ví dụ tìm 7 trong [1,3,5,7,9]: chọn chỉ số giữa2 là5; vì7>5, xét phần phải [7,9]; giữa mới là7, tìm thấy chỉ số3. Với [1,3,5] tìm4, khoảng tìm cuối cùng rỗng; trả “không tìm thấy”, không trả phần tử gần nhất nếu yêu cầu là tìm đúng.

## 6. Stack, queue và lựa chọn cấu trúc
Stack theo LIFO: push A, push B, pop trả B, còn A. Queue theo FIFO: enqueue A, enqueue B, dequeue trả A, còn B. Kiểm tra trạng thái rỗng trước pop/dequeue; hành vi báo lỗi hay trả giá trị đặc biệt phải được quy định trong giao diện.

Ứng dụng: stack lưu lời gọi đệ quy hoặc thao tác undo; queue quản lý tác vụ chờ và BFS. Mảng thuận lợi truy cập bằng chỉ số; danh sách liên kết thuận lợi thêm đầu khi đã có head, nhưng tìm phần tử vẫn O(n). Không có cấu trúc tốt nhất cho mọi thao tác.

## 7. Bài luyện có đáp án kiểm chứng
**Bài 1:** Stack push1,push2,pop,push3,pop. Đáp án: hai lần pop trả2 rồi3; còn1. **Bài 2:** Queue enqueue1,enqueue2,dequeue,enqueue3,dequeue. Đáp án: trả1 rồi2; còn3.

**Bài 3:** Hai vòng lặp nối tiếp, mỗi vòng n² bước, tổng độ phức tạp? O(n²), vì 2n² chỉ khác hệ số. **Bài 4:** Vòng lặp bắt đầu i=1, mỗi lượt i*=2 đến khi i>=n có O(log n) lượt; với n=8 có3 lần nhân:1→2→4→8.

**Bài 5:** Kiểm tra dấu ngoặc “([])” bằng stack. Đáp án: đẩy '(' rồi '['; gặp']' khớp'[' thì pop; gặp')' khớp'(' thì pop; cuối cùng stack rỗng nên hợp lệ. Chuỗi “([)]” không hợp lệ vì dấu')' không khớp đỉnh'['.

## 8. Lập kế hoạch học dựa trên dữ liệu có thật
Ví dụ còn3bài: ghi từng bài, hạn nộp và kiến thức thiếu trước khi xếp lịch. Nếu chưa có hạn, không tự bịa hạn. Kế hoạch3ngày minh họa: ngày1 đọc yêu cầu và làm bài nền tảng; ngày2 làm bài tiếp theo, ghi lỗi; ngày3 hoàn thiện bài còn lại và kiểm tra/nộp nếu còn được phép. Đổi thứ tự theo hạn thật và hướng dẫn của giảng viên.

Nếu học phần đã chốt đủ9buổi, không khuyên “đi đủ các buổi còn lại”. Nên xác minh dữ liệu, hỏi giảng viên về hỗ trợ hợp lệ và tập trung kiến thức/bài tập còn có thể xử lý. Nếu chưa giao bài hoặc chưa chấm điểm, nói chưa đủ dữ liệu đánh giá điểm; không coi điểm mặc định0 là kết quả đã chấm.

<!-- VECTOR_LINKS_START -->
---
## 🔗 Liên kết Ngữ nghĩa Vector (ChromaDB Semantic Links)
> *Tự động tính toán bởi `ObsidianVaultSync` & `ChromaDB` (768-dim Vector Cosine Similarity) giúp hiển thị mạng lưới liên kết ngữ nghĩa trực tiếp trên **Obsidian Graph View**.*

- [[mon-hoc/concept_cay_va_do_thi|CONCEPT LEVEL 2-3: CÂY NHỊ PHÂN & ĐỒ THỊ (TREES & GRAPHS)]] — **Cosine Similarity: `64.7%`** *(Mức độ: Mạnh)*
- [[mon-hoc/concept_con_tro_de_quy|CONCEPT LEVEL 1: CON TRỎ, QUẢN LÝ BỘ NHỚ & ĐỆ QUY (POINTERS & RECURSION)]] — **Cosine Similarity: `64.0%`** *(Mức độ: Mạnh)*
- [[huong-dan-can-thiep/kich_ban_tu_van_sinh_vien_nguy_co|HƯỚNG DẪN CỐ VẤN HỌC TẬP: CAN THIỆP SINH VIÊN CÓ NGUY CƠ CAO]] — **Cosine Similarity: `51.5%`** *(Mức độ: Mạnh)*
- [[README|📚 CƠ SỞ TRI THỨC HỆ THỐNG GNN-EDUGUARD]] — **Cosine Similarity: `50.7%`** *(Mức độ: Mạnh)*
<!-- VECTOR_LINKS_END -->
