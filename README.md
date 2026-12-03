# GNN-EduGuard — Hệ thống Cảnh báo Sớm Học vụ & Cố vấn Học tập Thông minh

[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Python 3.12](https://img.shields.io/badge/Python-3.12-3776AB?logo=python)](https://www.python.org/)
[![FastAPI](https://img.shields.io/badge/FastAPI-0.110+-009688?logo=fastapi)](https://fastapi.tiangolo.com/)
[![PostgreSQL](https://img.shields.io/badge/PostgreSQL-Supabase_3NF-336791?logo=postgresql)](https://www.postgresql.org/)
[![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker)](https://www.docker.com/)

---

## 1. Giới thiệu đề tài

**GNN-EduGuard** là hệ thống **Cảnh báo Sớm Học vụ (Early Warning System)** và **Cố vấn Học tập Thông minh** hỗ trợ nhà trường, cố vấn học tập/giảng viên và sinh viên phát hiện sớm nguy cơ học vụ (rớt môn, cảnh cáo học vụ, bỏ học) để can thiệp kịp thời theo vòng lặp khép kín (*Closed-Loop Intervention*).

Hệ thống kết hợp giữa:
- **Mô hình học máy đồ thị (Graph Neural Network / Temporal GNN)** phân tích đồng thời điểm danh, tiến độ bài tập, GPA các kỳ và ngữ cảnh tương quan trong lớp học.
- **Trợ lý AI cố vấn học tập ứng dụng RAG (Retrieval-Augmented Generation)** kết hợp **Google Gemini API** và kho tri thức quy chế/môn học (`knowledge-vault`) lưu trên **ChromaDB** để giải thích nguyên nhân nguy cơ và đề xuất kịch bản can thiệp phù hợp.
- **Nền tảng Web quản trị đa vai trò (RBAC)** trực quan cho Quản trị viên (Admin), Giảng viên/Cố vấn (Advisor) và Sinh viên (Student).

---

## 2. Công nghệ sử dụng

### Frontend & Backend Web (`GNN-EduGuard/`)
- **Framework:** ASP.NET Core 10.0 (MVC Razor Views + RESTful Web API)
- **Giao diện (UI/UX):** Bootstrap 5.3, Chart.js 4, Phosphor Icons, hệ thống giao diện Astryx (hỗ trợ 4 theme màu + chế độ Sáng/Tối)
- **ORM & Cơ sở dữ liệu:** Entity Framework Core + Npgsql kết nối **PostgreSQL / Supabase** (chuẩn hóa 3NF gồm 10 bảng, bật Row Level Security)
- **Xác thực & Bảo mật:** Cookie Authentication kết hợp RBAC (`Admin`, `Advisor`, `Student`), `CredentialVersion` thu hồi phiên cũ khi đổi mật khẩu, CSRF Anti-Forgery Token, Rate Limiting, Waiting Room Middleware và Security Headers (CSP, HSTS, X-Frame-Options)
- **Tích hợp Email & Excel:** SMTP Gmail (hỗ trợ chế độ `DryRun`), đọc/xuất tệp Excel (`.xlsx`) trực tiếp

### AI Microservice (`ai-service/`)
- **API Server:** Python 3.12, FastAPI, Uvicorn, Pydantic
- **Machine Learning / GNN:** NumPy, Pandas, Scikit-learn, NetworkX (xây dựng đồ thị Ego-Graph, mô hình GNN theo thời gian, hiệu chuẩn xác suất và giải thích đặc trưng)
- **RAG & LLM:** Google Gemini API (`gemini-3.6-flash`, `gemini-embedding-001`), ChromaDB Vector Store, Watchdog (tự động đồng bộ kho tri thức `knowledge-vault`)

### Triển khai & Kiểm thử (`deploy/`, `tests/`)
- **Containerization:** Docker & Docker Compose (`compose.yaml`, `GNN-EduGuard/Dockerfile`, `ai-service/Dockerfile`)
- **Reverse Proxy:** Nginx (`deploy/nginx.conf`)
- **Testing:** Pytest (`ai-service/tests/`), .NET Security & Presentation Checks (`tests/AccountSecurityChecks`, `tests/AdmissionChecks`, `tests/ModelPresentationChecks`), Smoke Test (`tests/security_smoke.py`)

---

## 3. Các chức năng chính

### Phân quyền & Quản lý tài khoản (RBAC)
- **Quản trị viên (Admin):** Quản lý toàn bộ lớp học, tạo và phân quyền lớp cho giảng viên, cấp/đặt lại mật khẩu tài khoản (`/Account/Credentials`).
- **Giảng viên / Cố vấn (Advisor):** Quản lý sinh viên, điểm danh, điểm bài tập, dự báo nguy cơ và ghi nhận can thiệp trong phạm vi các lớp được phân công.
- **Sinh viên (Student):**
  - Khi thêm sinh viên vào hệ thống, tài khoản được **cấp tự động** với **Tên đăng nhập = MSSV** và **Mật khẩu mặc định = MSSV**.
  - Xem lộ trình học tập cá nhân, chuyên cần, điểm số, mức cảnh báo và tương tác trợ lý học tập.
  - Tự đổi mật khẩu cá nhân tại mục **Đổi mật khẩu** (`/Account/ChangePassword`) để bảo vệ tài khoản và thu hồi các phiên cũ.

### Nhập liệu & Quản lý học tập
- **Nhập danh sách sinh viên từ Excel (`.xlsx`):** Hỗ trợ nhập đơn sheet hoặc **nhập trọn gói hồ sơ lớp đa sheet** (`Sinh_vien`, `Kiem_tra`, `Bai_tap`, `Diem_danh`) có xem trước (Dry-run Preview) và tự động chạy dự báo GNN hàng loạt.
- **Quản lý điểm danh & điểm bài tập:** Tải bảng điểm danh theo buổi (chuẩn 9 buổi), bảng điểm kiểm tra/bài tập, xuất báo cáo tổng hợp Excel (`.xlsx`).

### Dự báo AI & Can thiệp vòng lặp khép kín
- **Dashboard tổng quan:** Thống kê phân bố nguy cơ (Nguy cơ cao, Trung bình, An toàn), biểu đồ trực quan và danh sách sinh viên cần ưu tiên hỗ trợ.
- **Dự báo nguy cơ bằng GNN & Giải thích (Explainability):** Đưa ra xác suất rủi ro, phân mức cảnh báo và yếu tố rủi ro chính (Top Risk Factor) của từng sinh viên.
- **Cảnh báo qua Email & Phản hồi bằng mã 32 ký tự:** Gửi email cảnh báo học vụ kèm mã xác thực một lần để sinh viên gửi cam kết khắc phục mà không cần đăng nhập (`/Account/WarningReply`), sau đó hệ thống theo dõi cải thiện sau can thiệp.
- **Trợ lý AI Cố vấn Học tập (RAG + Gemini):** Hỏi đáp quy chế học vụ, tư vấn phương pháp học tập và gợi ý kịch bản can thiệp dựa trên kho tri thức `knowledge-vault`.

---

## 4. Cấu trúc thư mục dự án

```text
GNN-EduGuard/
├── GNN-EduGuard/                  # Web Application (Frontend Razor Views + Backend ASP.NET Core 10)
│   ├── Controllers/               # MVC Controllers & REST API Controllers (Api/)
│   ├── Data/
│   │   ├── ApplicationDbContext.cs
│   │   ├── DatabaseInitializer.cs # Khởi tạo schema & đồng bộ dữ liệu ban đầu
│   │   └── schema_3nf.sql         # Script SQL PostgreSQL/Supabase chuẩn 3NF (10 bảng + RLS)
│   ├── Models/                    # Domain Models, EF Entities & ViewModels
│   ├── Security/                  # Rate Limiting, Waiting Room & Web Security
│   ├── Services/                  # Nghiệp vụ tài khoản, điểm danh, điểm số, can thiệp, GNN Client, SMTP
│   ├── Views/                     # Giao diện Razor (.cshtml) cho Account, Home, Students, Shared
│   ├── wwwroot/                   # CSS (Astryx Themes), JS, Icons, Templates
│   └── Dockerfile                 # Dockerfile đóng gói Web App
├── ai-service/                    # AI Microservice (Python FastAPI + GNN + RAG)
│   ├── agent/                     # Trợ lý học tập Gemini & logic tư vấn
│   ├── gnn/                       # Huấn luyện, đánh giá, suy luận GNN & giải thích mô hình
│   ├── rag/                       # Embedder, ChromaDB Vector Store, Obsidian Watcher
│   ├── tests/                     # Bộ kiểm thử Pytest cho API, GNN, RAG, bảo mật
│   ├── main.py                    # Điểm khởi chạy FastAPI (:8000)
│   ├── requirements.txt           # Thư viện Python (Local)
│   ├── requirements-docker.txt    # Thư viện Python (Docker)
│   └── Dockerfile                 # Dockerfile đóng gói AI Service
├── knowledge-vault/               # Kho tri thức Markdown (quy chế, môn học, kịch bản can thiệp, dataset)
├── deploy/
│   └── nginx.conf                 # Cấu hình Reverse Proxy Nginx cho môi trường triển khai
├── tests/                         # Bộ kiểm thử bảo mật & trình bày (.NET & Python smoke test)
├── compose.yaml                   # Triển khai đồng thời Web App & AI Service bằng Docker Compose
├── start_all.ps1                  # Script khởi động nhanh cả AI Service và Web App trên Windows
├── .env.example                   # Mẫu biến môi trường cấu hình
└── GNN-EduGuard.slnx              # File Solution .NET
```

---

## 5. Hướng dẫn cài đặt và chạy chương trình

### Yêu cầu môi trường
- **.NET SDK 10.0** trở lên
- **Python 3.11 / 3.12**
- **PostgreSQL 15+** (hoặc dự án **Supabase PostgreSQL**)
- *(Tùy chọn)* **Docker Desktop** nếu triển khai qua Docker Compose
- *(Tùy chọn)* **Google Gemini API Key** (tạo tại [Google AI Studio](https://aistudio.google.com/apikey)) để bật đầy đủ trợ lý AI & RAG

---

### Bước 1: Clone mã nguồn và cấu hình biến môi trường

```bash
git clone https://github.com/minhducnehi/GNN-EduGuard.git
cd GNN-EduGuard
```

Tạo file `.env` từ file mẫu `.env.example`:

```powershell
Copy-Item .env.example .env
```

Mở file `.env` và điền các thông tin cần thiết:
- `ConnectionStrings__DefaultConnection`: Chuỗi kết nối PostgreSQL / Supabase.
- `GEMINI_API_KEY`: API key của Google Gemini *(nếu để trống, chatbot vẫn chạy ở chế độ dự phòng theo quy tắc)*.
- `Smtp__DryRun=true`: Để `true` khi chạy thử cục bộ (không gửi email thật); điền `Smtp__Email` và `Smtp__AppPassword` nếu muốn gửi email thật.

### Bước 2: Khởi tạo Cơ sở dữ liệu
Hệ thống có sẵn script SQL chuẩn 3NF tại `GNN-EduGuard/Data/schema_3nf.sql`.
- **Cách 1 (Tự động):** Khi khởi động `GNN-EduGuard`, `DatabaseInitializer` sẽ tự động tạo đầy đủ 10 bảng (nếu chưa có) và đồng bộ dữ liệu khởi tạo.
- **Cách 2 (Chạy SQL thủ công):** Mở Supabase SQL Editor hoặc `psql` và chạy toàn bộ nội dung file `GNN-EduGuard/Data/schema_3nf.sql`.

---

### Cách A: Chạy cục bộ (Local Development — Khuyên dùng trên Windows)

1. **Tạo môi trường ảo Python và cài đặt thư viện cho `ai-service`:**
   ```powershell
   cd ai-service
   python -m venv .venv
   .\.venv\Scripts\Activate.ps1
   pip install -r requirements.txt
   cd ..
   ```

2. **Khởi động toàn bộ hệ thống bằng 1 lệnh PowerShell:**
   ```powershell
   .\start_all.ps1
   ```
   Script sẽ tự động khởi chạy:
   - **AI Microservice (FastAPI):** `http://127.0.0.1:8000` (Swagger Docs: `http://127.0.0.1:8000/docs`)
   - **Web App GNN-EduGuard (ASP.NET Core):** `http://127.0.0.1:5184`

   *(Hoặc có thể chạy tách 2 terminal: Terminal 1 chạy `uvicorn main:app --host 127.0.0.1 --port 8000` trong `ai-service/`, Terminal 2 chạy `dotnet run --launch-profile http` trong `GNN-EduGuard/`).*

3. **Đăng nhập hệ thống (môi trường Development):**
   - **Quản trị viên (Admin):** `admin` / `123456`
   - **Giảng viên (Advisor):** `gv.cntta` / `123456` hoặc `gv.cnttc` / `123456`
   - **Sinh viên (Student):** Dùng **MSSV** làm cả Tên đăng nhập và Mật khẩu mặc định (ví dụ: `SV0001` / `SV0001`), sau đó có thể đổi mật khẩu tại `/Account/ChangePassword`.

---

### Cách B: Triển khai bằng Docker Compose (Production)

1. Điền đầy đủ các biến bắt buộc trong `.env`:
   - `ConnectionStrings__DefaultConnection` (với `SSL Mode=VerifyFull`)
   - `AI_SERVICE_API_KEY` (chuỗi ngẫu nhiên tối thiểu 32 ký tự)
   - `AllowedHosts` (tên miền triển khai)
   - `Security__BootstrapAdminPassword` (mật khẩu Admin khởi tạo tối thiểu 12 ký tự, ít nhất 6 ký tự khác nhau)
   - `GEMINI_API_KEY`

2. Build và chạy container:
   ```bash
   docker compose up -d --build
   ```

3. Web App sẽ lắng nghe trên `127.0.0.1:${WEB_PORT:-8686}` (kết hợp `deploy/nginx.conf` để cấu hình HTTPS Reverse Proxy).

---

## 6. Chạy kiểm thử (Testing)

- **Kiểm thử bảo mật & xử lý tải lên (.NET):**
  ```powershell
  dotnet run --project tests\AccountSecurityChecks\AccountSecurityChecks.csproj
  ```
- **Kiểm thử AI Service (Pytest):**
  ```powershell
  cd ai-service
  .\.venv\Scripts\pytest
  ```
- **Smoke test tích hợp (khi hệ thống đang chạy ở Development):**
  ```powershell
  .\ai-service\.venv\Scripts\python.exe tests\security_smoke.py
  ```
