# Kết quả huấn luyện từng trường

Mỗi dòng trong báo cáo tương ứng với một cây quyết định đã lưu, dùng một cột đầu vào và một nhãn. Hai cột F1 trung bình theo lớp cho biết kết quả trên tập xác thực và kiểm tra. Các mô hình nằm trong thư mục ai-service/data/field_models, theo tên nhánh.

Bộ ZIP giả lập có 1.000 sinh viên, 62 trường thuộc 8 nhánh và hai mục tiêu. Có 700 sinh viên trong tập huấn luyện, 150 trong xác thực và 150 trong kiểm tra. Mỗi mục tiêu chỉ dùng các hồ sơ có nhãn đã biết. Các trường khảo sát tùy chọn nằm trong phạm vi thử nghiệm giả lập.

15 trang Excel trùng nội dung các CSV tương ứng. Bảng X_features lặp lại dữ liệu của tám nhánh. Mỗi mô hình chỉ đọc một bản của trường nguồn. Hai bản CSV UCI thôi học có cùng SHA-256. Với UCI Performance, Toán và Tiếng Bồ Đào Nha được huấn luyện riêng.

Các thí nghiệm lịch sử từng ghép nhiều trường. Báo cáo bên dưới ghi kết quả huấn luyện lại theo từng cột. Những mô hình EduGuard theo tuần dùng giá trị của một kênh tại đúng tuần ghi trong tên báo cáo. HGT đang phục vụ dự đoán vẫn là một mô hình đa đầu vào.

- [[ml-experiments/tung-truong/BaiTapLMS|Bài tập và hệ thống quản lý học tập]]
- [[ml-experiments/tung-truong/ChuyenCan|Chuyên cần]]
- [[ml-experiments/tung-truong/DinhHuong|Định hướng học tập]]
- [[ml-experiments/tung-truong/EduGuard-Tuan-12|EduGuard – Tuần 12]]
- [[ml-experiments/tung-truong/EduGuard-Tuan-16|EduGuard – Tuần 16]]
- [[ml-experiments/tung-truong/EduGuard-Tuan-2|EduGuard – Tuần 2]]
- [[ml-experiments/tung-truong/EduGuard-Tuan-4|EduGuard – Tuần 4]]
- [[ml-experiments/tung-truong/EduGuard-Tuan-8|EduGuard – Tuần 8]]
- [[ml-experiments/tung-truong/EduGuard|EduGuard]]
- [[ml-experiments/tung-truong/HocLuc|Học lực]]
- [[ml-experiments/tung-truong/HoTroNhaTruong|Hỗ trợ của nhà trường]]
- [[ml-experiments/tung-truong/OULAD|Dữ liệu học tập trực tuyến OULAD]]
- [[ml-experiments/tung-truong/SinhHoat|Sinh hoạt]]
- [[ml-experiments/tung-truong/SucKhoeGiaDinh|Sức khỏe và gia đình]]
- [[ml-experiments/tung-truong/TaiChinh|Tài chính]]
- [[ml-experiments/tung-truong/UCI-Dropout|UCI – Tình trạng học tập của sinh viên]]
- [[ml-experiments/tung-truong/UCI-mat|UCI – Môn Toán]]
- [[ml-experiments/tung-truong/UCI-por|UCI – Môn tiếng Bồ Đào Nha]]

## Tra cứu trường

[[tu-dien-truong/Tra-cuu-truong|Tra cứu trường dữ liệu theo nguồn]]
