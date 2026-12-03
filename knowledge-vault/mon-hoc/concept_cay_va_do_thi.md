---
tags:
  - concept
  - mon-hoc
  - cs201
aliases:
  - Cây Nhị Phân & Đồ Thị
  - Trees & Graphs
---

# CONCEPT LEVEL 2-3: CÂY NHỊ PHÂN & ĐỒ THỊ (TREES & GRAPHS)

> Khái niệm nâng cao thuộc [[mon-hoc/cau_truc_mon_hoc_va_concept|Cấu trúc Môn học & Cây Khái niệm CS201]], phụ thuộc chặt chẽ vào [[mon-hoc/concept_con_tro_de_quy|Con trỏ, Quản lý bộ nhớ & Đệ quy]].

## 1. Nội dung Trọng tâm (Buổi 5 – Buổi 9 / 9 Buổi)
- **Cây Nhị phân Tìm kiếm (BST) & Cây Cân bằng (AVL):** Duyệt cây đệ quy (`Pre-order`, `In-order`, `Post-order`), phép xoay cân bằng cây.
- **Đồ thị (Graphs):** Biểu diễn bằng danh sách kề (*Adjacency List*), duyệt đồ thị theo chiều rộng (`BFS`) và chiều sâu (`DFS`), thuật toán đường đi ngắn nhất (`Dijkstra`).

## 2. Lan truyền Rủi ro Học vụ & Hướng Can thiệp
- Hổng kiến thức [[mon-hoc/concept_con_tro_de_quy|Con trỏ & Đệ quy]] là lý do nên ôn nền tảng trước khi học cây. Chưa có bằng chứng trong kho này để gán một xác suất trượt thi cụ thể từ việc vắng học; không suy ra xác suất hoặc quyết định học vụ từ ví dụ sư phạm.
- **Khuyến nghị từ RAG Agent:** Áp dụng [[huong-dan-can-thiep/kich_ban_tu_van_sinh_vien_nguy_co|Kịch bản Tư vấn Sinh viên Nguy cơ Cao]] — chia nhỏ bài tập duyệt cây BST bằng hình vẽ minh họa từng bước trước khi viết code.

## 3. Ví dụ nguyên bản: cây tìm kiếm nhị phân
Tài liệu học tập minh họa do dự án biên soạn, chưa được giảng viên duyệt. Chèn lần lượt 4,2,6,1,3,5,7 vào BST không có khóa trùng: gốc 4; nhánh trái gốc 2 có con 1 và 3; nhánh phải gốc 6 có con 5 và 7. Mỗi khóa bên trái nhỏ hơn nút, bên phải lớn hơn nút.

Duyệt in-order (trái, gốc, phải): 1,2,3,4,5,6,7. Pre-order (gốc, trái, phải): 4,2,1,3,6,5,7. Post-order (trái, phải, gốc): 1,3,2,5,7,6,4. BFS theo mức: 4,2,6,1,3,5,7. Mỗi thứ tự có mục đích khác nhau; không hoán đổi tên.

Tìm 5 trong cây trên: so với 4 đi phải, so với 6 đi trái, gặp 5. BST có chiều cao h tìm kiếm O(h); cây cân bằng thường h=O(log n), cây lệch có thể h=O(n). Chèn 1,2,3,4 vào BST thường không tự cân bằng, tạo chuỗi nghiêng phải.

## 4. Ví dụ BFS và DFS có thứ tự rõ ràng
Đồ thị vô hướng: A kề B,C; B kề A,D; C kề A,D; D kề B,C. Xét hàng xóm theo thứ tự chữ cái. BFS từ A dùng queue và đánh dấu khi đưa vào queue: A,B,C,D. Đường đi ngắn nhất từ A tới D có 2 cạnh, có thể là A-B-D hoặc A-C-D.

DFS đệ quy trên cùng đồ thị, thăm hàng xóm theo chữ cái: A,B,D,C. Cần tập visited vì đồ thị có chu trình; nếu không có visited có thể lặp vô hạn. BFS tìm đường ít cạnh nhất trên đồ thị không trọng số; DFS không bảo đảm đường ngắn nhất.

```python
from collections import deque
def bfs(graph, start):
    seen, queue, order = {start}, deque([start]), []
    while queue:
        node = queue.popleft()
        order.append(node)
        for neighbor in graph.get(node, []):
            if neighbor not in seen:
                seen.add(neighbor)
                queue.append(neighbor)
    return order
```

Với danh sách kề, BFS/DFS mất O(V+E), visited dùng O(V). Ma trận kề dùng O(V²) chỗ, hợp khi cần tra cạnh nhanh và đồ thị đủ nhỏ; danh sách kề thường phù hợp đồ thị thưa. Duyệt từ một đỉnh không tự thăm các thành phần không liên thông.

## 5. Đường đi ngắn nhất có trọng số
Ví dụ có hướng: A→B trọng số 2, A→C trọng số 5, B→C trọng số 1. Dijkstra từ A: ban đầu d(A)=0, d(B)=d(C)=∞; xử lý A cho d(B)=2,d(C)=5; xử lý B cải thiện d(C)=3; đường tối ưu A-B-C. BFS sẽ không xét tổng trọng số này.

Dijkstra giả định trọng số không âm; không áp dụng nguyên xi khi có cạnh âm. Ví dụ S→A=2, S→B=5, B→A=−4: nếu chốt A sớm sẽ bỏ lỡ đường S-B-A có tổng 1. Có thể dùng thuật toán hỗ trợ cạnh âm như Bellman–Ford và kiểm tra chu trình âm; không hứa đường tối ưu hữu hạn nếu chu trình âm nằm trên đường liên quan.

## 6. Bài luyện cây/đồ thị và đáp án
**Bài 1:** Chèn 3,1,2 vào BST. Đáp án: gốc3, con trái1, 1 có con phải2; in-order1,2,3. Nếu cân bằng AVL, đây là trường hợp trái-phải: xoay trái tại1 rồi xoay phải tại3, được gốc2 với con1,3.

**Bài 2:** Cây nhị phân có phải nút nào cũng có đúng hai con? Không, mỗi nút có tối đa hai con; lá có0 con. **Bài 3:** Cây vô hướng liên thông n đỉnh có bao nhiêu cạnh? n−1. Một đồ thị có n−1 cạnh nhưng không liên thông chưa đủ để kết luận là cây.

**Bài 4:** Thêm đỉnh E cô lập vào ví dụ A,B,C,D. BFS(A) vẫn trả A,B,C,D; muốn duyệt toàn đồ thị phải chạy từ từng đỉnh chưa visited, khi đó thêm E. **Bài 5:** Xóa nút BST có hai con có thể thay khóa bằng nút nhỏ nhất của cây con phải (successor), rồi xóa nút successor ở vị trí cũ.

<!-- VECTOR_LINKS_START -->
---
## 🔗 Liên kết Ngữ nghĩa Vector (ChromaDB Semantic Links)
> *Tự động tính toán bởi `ObsidianVaultSync` & `ChromaDB` (768-dim Vector Cosine Similarity) giúp hiển thị mạng lưới liên kết ngữ nghĩa trực tiếp trên **Obsidian Graph View**.*

- [[mon-hoc/cau_truc_mon_hoc_va_concept|CẤU TRÚC MÔN HỌC & CÂY KHÁI NIỆM (CONCEPTS)]] — **Cosine Similarity: `64.7%`** *(Mức độ: Mạnh)*
- [[mon-hoc/concept_con_tro_de_quy|CONCEPT LEVEL 1: CON TRỎ, QUẢN LÝ BỘ NHỚ & ĐỆ QUY (POINTERS & RECURSION)]] — **Cosine Similarity: `57.5%`** *(Mức độ: Mạnh)*
- [[huong-dan-can-thiep/kich_ban_tu_van_sinh_vien_nguy_co|HƯỚNG DẪN CỐ VẤN HỌC TẬP: CAN THIỆP SINH VIÊN CÓ NGUY CƠ CAO]] — **Cosine Similarity: `49.0%`** *(Mức độ: Mạnh)*
- [[quy-che/quy_dinh_diem_danh_9_buoi|QUY ĐỊNH ĐIỂM DANH CHUYÊN CẦN 9 BUỔI/HỌC KỲ & NGƯỠNG CẤM THI 80%]] — **Cosine Similarity: `48.3%`** *(Mức độ: Mạnh)*
<!-- VECTOR_LINKS_END -->
