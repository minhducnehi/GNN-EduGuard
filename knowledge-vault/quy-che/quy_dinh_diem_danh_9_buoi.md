---
tags:
  - quy-che
  - diem-danh
  - canh-bao-hoc-vu
aliases:
  - Quy định Điểm danh 9 Buổi
---

# CẤU HÌNH MINH HỌA: CHUYÊN CẦN 9 BUỔI VÀ NGƯỠNG 80%

> Trạng thái: cấu hình DEMO của GNN-EduGuard, chưa được trường/giảng viên phê duyệt. Chưa có số quyết định, đơn vị ban hành hay ngày hiệu lực. Tài liệu dùng để giải thích phép tính; không thay thế quy chế chính thức hoặc quyết định cho dự thi.

## 1. Bảng Quy đổi Chuyên cần 9 Buổi/Học kỳ
Học phần có 9 buổi, mỗi buổi 5 tiết, tổng cộng 45 tiết. Tỷ lệ chuyên cần bằng số tiết có mặt chia cho 45, nhân 100. Ngưỡng 80% tương ứng 36 tiết. Khi điểm danh theo nguyên buổi, cần ít nhất 8 buổi (40 tiết).

| Số buổi có mặt | Số buổi vắng | Tỷ lệ chuyên cần (`attendance_rate`) | Trạng thái học vụ & Dự báo GNN |
| :---: | :---: | :---: | :--- |
| **9/9 buổi** | 0 buổi | `100.0%` | Đạt chuẩn chuyên cần xuất sắc |
| **8/9 buổi** | 1 buổi | `88.9%` | Đạt ngưỡng chuyên cần trong cấu hình minh họa; chưa kết luận toàn bộ điều kiện dự thi |
| **7/9 buổi** | 2 buổi | `77.8%` | Dưới ngưỡng chuyên cần minh họa; cần đối chiếu quy chế chính thức và giảng viên |
| **$\le$ 6/9 buổi** | $\ge 3$ buổi | $\le 66.7\%$ | Dưới ngưỡng chuyên cần minh họa; không tự động suy ra quyết định cấm thi |

## 2. Điểm quy đổi, thời điểm đánh giá và dữ liệu thiếu
Khi hệ thống cho phép điểm quy đổi nửa buổi do đi muộn, ngưỡng là `điểm có mặt / tổng điểm >= 0.8`, không ép mọi trường hợp thành buổi nguyên. Ví dụ 7,5/9 = 83,33% đạt ngưỡng minh họa; 7/9 = 77,78% chưa đạt. Quy tắc trừ điểm đi muộn phải được xác nhận riêng.

Trong học phần đang diễn ra, tỷ lệ hiện tại là số điểm có mặt chia số buổi **đã chốt**. Ví dụ 2/5 = 40% hiện tại; nếu dự đủ 4 buổi còn lại thì tối đa 6/9 = 66,67%. Không nói người học chắc chắn phục hồi 80% chỉ bằng đi học đầy đủ.

Ví dụ khác: đã chốt 5 buổi và có 3,5 điểm, tỷ lệ hiện tại là 70%. Nếu dự đủ 4 buổi còn lại thì tối đa 7,5/9 = 83,33%. Vì thế không kết luận chắc chắn mất điều kiện chỉ từ tỷ lệ giữa kỳ dưới 80%. Khi đã chốt đủ 9 buổi, không còn buổi thường lệ để cải thiện; cần hỏi giảng viên về phương án hợp lệ.

Nếu tổng buổi đã chốt bằng 0 thì chưa có tỷ lệ chuyên cần. Không thay dữ liệu thiếu bằng kết quả 0% hoặc kết luận học kém. Vắng có phép, học bù và miễn chuyên cần chỉ được xử lý theo văn bản thực tế của học phần.

## 3. Hỗ trợ học tập
- Khi sinh viên vắng mặt ở các buổi học nền tảng (buổi 2–4), sinh viên thường bỏ lỡ kiến thức [[mon-hoc/concept_con_tro_de_quy|Con trỏ & Đệ quy]], dẫn đến không làm được bài tập [[mon-hoc/concept_cay_va_do_thi|Cây Nhị Phân & Đồ Thị]] ở các buổi 6–9.
- Cố vấn học tập cần đối chiếu đồng thời dữ liệu điểm danh và cây khái niệm [[mon-hoc/cau_truc_mon_hoc_va_concept|Cấu trúc Môn học CS201]] để yêu cầu sinh viên học bù ngay khi mới vắng 1/9 buổi.

<!-- VECTOR_LINKS_START -->
---
## 🔗 Liên kết Ngữ nghĩa Vector (ChromaDB Semantic Links)
> *Tự động tính toán bởi `ObsidianVaultSync` & `ChromaDB` (768-dim Vector Cosine Similarity) giúp hiển thị mạng lưới liên kết ngữ nghĩa trực tiếp trên **Obsidian Graph View**.*

- [[quy-che/quy_che_canh_bao_hoc_vu|QUY CHẾ CẢNH BÁO HỌC VỤ, ĐIỂM DANH CHUYÊN CẦN (9 BUỔI/KỲ) & ĐIỀU KIỆN DỰ THI]] — **Cosine Similarity: `69.8%`** *(Mức độ: Rất mạnh)*
- [[huong-dan-can-thiep/kich_ban_tu_van_sinh_vien_nguy_co|HƯỚNG DẪN CỐ VẤN HỌC TẬP: CAN THIỆP SINH VIÊN CÓ NGUY CƠ CAO]] — **Cosine Similarity: `59.1%`** *(Mức độ: Mạnh)*
- [[mon-hoc/concept_cay_va_do_thi|CONCEPT LEVEL 2-3: CÂY NHỊ PHÂN & ĐỒ THỊ (TREES & GRAPHS)]] — **Cosine Similarity: `48.3%`** *(Mức độ: Mạnh)*
- [[mon-hoc/concept_con_tro_de_quy|CONCEPT LEVEL 1: CON TRỎ, QUẢN LÝ BỘ NHỚ & ĐỆ QUY (POINTERS & RECURSION)]] — **Cosine Similarity: `46.7%`** *(Mức độ: Mạnh)*
<!-- VECTOR_LINKS_END -->
