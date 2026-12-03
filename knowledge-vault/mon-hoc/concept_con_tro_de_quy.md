---
tags:
  - concept
  - mon-hoc
  - cs201
aliases:
  - Con trỏ & Đệ quy
  - Pointers & Recursion
---

# CONCEPT LEVEL 1: CON TRỎ, QUẢN LÝ BỘ NHỚ & ĐỆ QUY (POINTERS & RECURSION)

> Khái niệm nền tảng thuộc [[mon-hoc/cau_truc_mon_hoc_va_concept|Cấu trúc Môn học & Cây Khái niệm CS201]], là điều kiện tiên quyết trực tiếp của [[mon-hoc/concept_cay_va_do_thi|Cây Nhị Phân & Đồ Thị (Trees & Graphs)]].

## 1. Nội dung Trọng tâm (Buổi 1 – Buổi 3 / 9 Buổi)
- **Con trỏ & Cấp phát động (Pointers & Dynamic Memory):** Hiểu địa chỉ ô nhớ, toán tử tham chiếu/giải tham chiếu, cấp phát `malloc/new` và giải phóng `free/delete` để xây dựng Node trong Linked List.
- **Đệ quy (Recursion) & Call Stack:** Điều kiện dừng (*base case*) và bước đệ quy (*recursive step*), phân tích ngăn xếp lời gọi hàm.

## 2. Dấu hiệu Rủi ro trên Đồ thị GNN (`GNNExplainer`)
- Sinh viên vắng mặt buổi 2–3 (xem [[quy-che/quy_dinh_diem_danh_9_buoi|Quy định Điểm danh 9 Buổi/Học kỳ]]) hoặc đạt điểm Quiz 1–2 dưới `5.0/10` sẽ có trọng số cạnh lỗi cao tại nút `Concept: Pointers & Recursion`.
- Theo [[huong-dan-can-thiep/kich_ban_tu_van_sinh_vien_nguy_co|Kịch bản Tư vấn Sinh viên Nguy cơ Cao]], sinh viên cần hoàn thành bộ bài tập tự luyện визуал hóa bộ nhớ (Python Tutor / Visualgo) trước khi bước sang tuần học [[mon-hoc/concept_cay_va_do_thi|Cây & Đồ thị]].

## 3. Ví dụ nguyên bản: điều kiện dừng và giai thừa
Tài liệu học tập minh họa do dự án biên soạn, chưa được giảng viên duyệt. Với số nguyên n ≥ 0, n! là tích các số từ 1 đến n; quy ước 0! = 1. Đệ quy cần điều kiện dừng và bước làm bài toán nhỏ hơn. Không gọi hàm mãi với cùng đầu vào.

```python
def factorial(n):
    if not isinstance(n, int) or isinstance(n, bool) or n < 0:
        raise ValueError("n phải là số nguyên không âm")
    if n <= 1:
        return 1
    return n * factorial(n - 1)
```

Tính factorial(3): gọi 3 → 2 → 1, tại 1 trả 1; quay lại 2 trả 2 × 1 = 2, quay lại 3 trả 3 × 2 = 6. Mỗi lời gọi chờ kết quả ở stack. Độ phức tạp thời gian O(n), bộ nhớ stack O(n). Bản lặp dùng biến tích có thể dùng O(1) bộ nhớ phụ; số nguyên Python vẫn có kích thước tăng theo giá trị.

## 4. Bài luyện đệ quy và đáp án
**Bài 1:** Viết tổng từ 1 đến n với n ≥ 0. Đáp án: S(0)=0, S(n)=n+S(n−1). S(4)=10. Cần kiểm tra n không âm, nếu không bước n−1 sẽ không tới 0.

**Bài 2:** Hàm `f(n)` trả 0 nếu n=0, ngược lại trả `1 + f(n//2)` với n nguyên dương. f(8)=4 vì các đầu vào là 8,4,2,1,0; độ sâu O(log n). Không đếm lượt tại 0 là một phép cộng.

**Bài 3:** Tại sao Fibonacci đệ quy ngây thơ chậm? Vì fib(n−1) và fib(n−2) tính lại nhiều bài toán con. Memoization lưu kết quả mỗi n để tránh lặp; với fib(0)=0, fib(1)=1, fib(6)=8. Không cần gọi mạng hay mô hình để tính ví dụ này.

## 5. Con trỏ và quyền sở hữu bộ nhớ
Ví dụ C++: `int x = 7; int* p = &x; *p = 9;` làm x trở thành 9. `p` chứa địa chỉ, `*p` truy cập giá trị tại địa chỉ, `&x` lấy địa chỉ x. Con trỏ null không trỏ tới đối tượng hợp lệ; kiểm tra trước khi giải tham chiếu.

Với `int* p = new int(5); delete p; p = nullptr;`, đối tượng được giải phóng sau delete. Dùng `*p` sau delete là lỗi use-after-free; gọi delete hai lần trên cùng địa chỉ đã giải phóng cũng sai. Cặp cấp phát phải tương ứng: new/delete, new[]/delete[], malloc/free. Không trộn các cặp.

Con trỏ trỏ vào biến cục bộ sẽ thành dangling pointer khi hàm kết thúc; không trả địa chỉ của biến cục bộ. Trong mã ứng dụng C++ nên ưu tiên đối tượng có vòng đời tự quản lý và smart pointer phù hợp thay vì quản lý sở hữu bằng con trỏ thô.

## 6. Danh sách liên kết: thao tác có thể kiểm tra
Danh sách 2 → 4 → 6 kết thúc bằng null. Thêm 1 vào đầu: tạo nút mới có `next = head`, rồi cập nhật `head = new_node`; được 1 → 2 → 4 → 6, O(1) nếu đã có head. Nếu gán head trước mà không lưu nút đầu cũ, có thể làm mất phần danh sách.

Xóa nút đầu: nếu head=null thì không làm gì; nếu có nút, lưu nút cũ, chuyển head sang old.next, rồi giải phóng nút cũ theo cơ chế của ngôn ngữ. Tìm giá trị trong danh sách đơn chưa sắp xếp mất O(n); truy cập phần tử thứ k không phải O(1) như mảng.

**Bài 4:** Với danh sách 2 → 4 → 6, thêm 3 sau nút 2. Đáp án: lưu liên kết cũ tới 4, cho 3.next trỏ 4 và 2.next trỏ 3; kết quả 2 → 3 → 4 → 6. **Bài 5:** Hai con trỏ cùng trỏ x, sửa qua một con trỏ thì giá trị đọc qua con trỏ kia cũng thay đổi; đó là aliasing, không phải bản sao độc lập.

<!-- VECTOR_LINKS_START -->
---
## 🔗 Liên kết Ngữ nghĩa Vector (ChromaDB Semantic Links)
> *Tự động tính toán bởi `ObsidianVaultSync` & `ChromaDB` (768-dim Vector Cosine Similarity) giúp hiển thị mạng lưới liên kết ngữ nghĩa trực tiếp trên **Obsidian Graph View**.*

- [[mon-hoc/cau_truc_mon_hoc_va_concept|CẤU TRÚC MÔN HỌC & CÂY KHÁI NIỆM (CONCEPTS)]] — **Cosine Similarity: `64.0%`** *(Mức độ: Mạnh)*
- [[mon-hoc/concept_cay_va_do_thi|CONCEPT LEVEL 2-3: CÂY NHỊ PHÂN & ĐỒ THỊ (TREES & GRAPHS)]] — **Cosine Similarity: `57.5%`** *(Mức độ: Mạnh)*
- [[quy-che/quy_dinh_diem_danh_9_buoi|QUY ĐỊNH ĐIỂM DANH CHUYÊN CẦN 9 BUỔI/HỌC KỲ & NGƯỠNG CẤM THI 80%]] — **Cosine Similarity: `46.7%`** *(Mức độ: Mạnh)*
- [[huong-dan-can-thiep/kich_ban_tu_van_sinh_vien_nguy_co|HƯỚNG DẪN CỐ VẤN HỌC TẬP: CAN THIỆP SINH VIÊN CÓ NGUY CƠ CAO]] — **Cosine Similarity: `45.8%`** *(Mức độ: Mạnh)*
<!-- VECTOR_LINKS_END -->
