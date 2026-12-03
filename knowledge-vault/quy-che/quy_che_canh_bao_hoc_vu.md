---
tags:
  - quy-che
  - diem-danh
  - canh-bao-hoc-vu
aliases:
  - Quy chế Cảnh báo Học vụ
---

# CẤU HÌNH MINH HỌA CẢNH BÁO HỌC TẬP CỦA GNN-EDUGUARD

> Trạng thái: DEMO của dự án, chưa được trường/giảng viên phê duyệt. Không có số quyết định hoặc ngày hiệu lực. AI không có thẩm quyền quyết định cấm thi, cảnh báo học vụ chính thức hay buộc thôi học. Cần văn bản của trường và xác nhận từ người có thẩm quyền.

## 1. Ba mức điểm cảnh báo trong ứng dụng
Điểm cảnh báo dưới 40% được hiển thị “An toàn”; từ 40% đến dưới 70% là “Nguy cơ vừa”; từ 70% là “Nguy cơ cao”. Đây là mức của **điểm mô hình/điểm tổng hợp** trong phần mềm, không phải kết quả học tập chắc chắn. Người có một buổi vắng không nhất thiết thuộc mức vừa; phải xem điểm đang có và dữ liệu nền.

Điểm cảnh báo là tín hiệu để ưu tiên hỗ trợ. Không diễn giải điểm 70% thành chắc chắn nghỉ học hoặc trượt môn. Không coi “An toàn” là bảo đảm đỗ. Dữ liệu thiếu, sai hoặc vừa được điều chỉnh cần được kiểm tra trước khi gửi cảnh báo.

## 2. Chuyên cần trong học phần minh họa
Học phần mẫu có 9 buổi × 5 tiết = 45 tiết. Ngưỡng cấu hình là 80% = 36/45 tiết. Nếu chỉ tính nguyên buổi thì cần ít nhất 8/9; nếu dùng điểm quy đổi thì 7,5/9 = 83,33% cũng đạt. Xem [[quy-che/quy_dinh_diem_danh_9_buoi|Cách tính chuyên cần minh họa]].

Vắng 2/9 buổi nguyên còn 7/9 = 77,78%, dưới ngưỡng minh họa; vắng 3/9 còn 66,67%, cũng dưới ngưỡng. Cả hai trường hợp đều cần đối chiếu quy chế chính thức, không có hai “mốc pháp lý” khác nhau do AI tự đặt. Điểm chuyên cần đạt 80% cũng chưa đủ để kết luận đã thỏa mọi điều kiện dự thi.

## 3. Những thông tin chưa có căn cứ chính thức
Kho này chưa có quy chế được trường phê duyệt về GPA tối thiểu, số tín chỉ nợ, học bổng, phúc khảo, học phí, bảo lưu, thời hạn đào tạo hoặc buộc thôi học. Không tự đưa ra con số hay trích dẫn văn bản không có trong nguồn. Cần hỏi tên trường, chương trình, năm áp dụng và văn bản còn hiệu lực, hoặc liên hệ phòng đào tạo.

## 4. Phản hồi có ích khi dữ liệu chưa đủ
Nêu rõ điều đã biết, điều chưa biết, phép tính có thể kiểm tra và bước liên hệ tiếp theo. Ví dụ: “Bạn đang có 7/9 buổi, tương đương 77,78%, dưới ngưỡng cấu hình 80%. Tôi chưa có quy chế chính thức của học phần để kết luận quyền dự thi; hãy kiểm tra cùng giảng viên/phòng đào tạo.”

## 5. Phạm vi dữ liệu trong câu trả lời
Danh sách TOP hồ sơ ưu tiên không phải toàn bộ lớp. Nếu tổng hợp nói lớp100người có20nguy cơ cao nhưng chỉ cung cấp2hồ sơ, phải nêu tổng20và danh sách2; không kết luận cảlớp chỉ có2. Hai hồ sơ ưu tiên đủ bài không chứng minh98người còn lại đủ bài. Nếu thiếu thống kê đầy đủ, nói rõ giới hạn.

Chỉ sử dụng hồ sơ mà người xem được phép truy cập. Không đoán điểm, danh tính hoặc nguy cơ của người khác. Dữ liệu mâu thuẫn như hoàn thành7/6bài cần được xác minh trước tư vấn; dữ liệu chưa có điểm không được thay bằng kết luận đã nhận0điểm.

<!-- VECTOR_LINKS_START -->
---
## 🔗 Liên kết Ngữ nghĩa Vector (ChromaDB Semantic Links)
> *Tự động tính toán bởi `ObsidianVaultSync` & `ChromaDB` (768-dim Vector Cosine Similarity) giúp hiển thị mạng lưới liên kết ngữ nghĩa trực tiếp trên **Obsidian Graph View**.*

- [[quy-che/quy_dinh_diem_danh_9_buoi|QUY ĐỊNH ĐIỂM DANH CHUYÊN CẦN 9 BUỔI/HỌC KỲ & NGƯỠNG CẤM THI 80%]] — **Cosine Similarity: `69.8%`** *(Mức độ: Rất mạnh)*
- [[huong-dan-can-thiep/kich_ban_tu_van_sinh_vien_nguy_co|HƯỚNG DẪN CỐ VẤN HỌC TẬP: CAN THIỆP SINH VIÊN CÓ NGUY CƠ CAO]] — **Cosine Similarity: `59.6%`** *(Mức độ: Mạnh)*
- [[gnn-ai/mo_hinh_gnn_eduguard|KIẾN TRÚC HETEROGENEOUS GNN, GNNEXPLAINER & CHROMADB VECTOR LINKER]] — **Cosine Similarity: `39.6%`** *(Mức độ: Liên quan)*
- [[README|📚 CƠ SỞ TRI THỨC HỆ THỐNG GNN-EDUGUARD]] — **Cosine Similarity: `37.1%`** *(Mức độ: Liên quan)*
<!-- VECTOR_LINKS_END -->
