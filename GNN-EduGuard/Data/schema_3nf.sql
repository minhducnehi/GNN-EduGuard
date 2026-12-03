-- ============================================================================
-- GNN-EduGuard: Sơ đồ Cơ sở dữ liệu PostgreSQL / Supabase Chuẩn hóa 3NF (10 bảng)
-- Đã tối ưu tên bảng ngắn gọn, tách riêng hồ sơ gốc & dự báo AI, tách bài tập & điểm,
-- và bật Row Level Security (RLS) để ẩn cảnh báo "KHÔNG GIỚI HẠN" & bảo mật API.
-- ============================================================================

CREATE TABLE IF NOT EXISTS public.classes (
    id SERIAL PRIMARY KEY,
    class_name VARCHAR(40) NOT NULL UNIQUE,
    created_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW()
);
COMMENT ON TABLE public.classes IS 'Danh mục lớp học (ví dụ: CNTT-K23A, CNTT-K23B)';

CREATE TABLE IF NOT EXISTS public.students (
    id INTEGER PRIMARY KEY,
    student_code VARCHAR(50) NOT NULL UNIQUE,
    full_name VARCHAR(200) NOT NULL,
    email VARCHAR(200) NOT NULL DEFAULT '',
    class_name VARCHAR(40) NOT NULL REFERENCES public.classes(class_name) ON UPDATE CASCADE ON DELETE RESTRICT,
    gender VARCHAR(20) NOT NULL DEFAULT '',
    age INTEGER NOT NULL DEFAULT 0,
    gpa_cumulative DOUBLE PRECISION NOT NULL DEFAULT 0,
    gpa_latest DOUBLE PRECISION NOT NULL DEFAULT 0,
    has_previous_gpa BOOLEAN NOT NULL DEFAULT TRUE,
    has_latest_gpa BOOLEAN NOT NULL DEFAULT TRUE,
    is_imported BOOLEAN NOT NULL DEFAULT TRUE
);
CREATE INDEX IF NOT EXISTS ix_students_class_name ON public.students(class_name);
COMMENT ON TABLE public.students IS 'Hồ sơ gốc của sinh viên và nền tảng GPA đầu vào';

CREATE TABLE IF NOT EXISTS public.student_risks (
    student_id INTEGER PRIMARY KEY REFERENCES public.students(id) ON DELETE CASCADE,
    attended_sessions DOUBLE PRECISION NOT NULL DEFAULT 0,
    total_sessions INTEGER NOT NULL DEFAULT 0,
    late_sessions INTEGER NOT NULL DEFAULT 0,
    completed_assignments INTEGER NOT NULL DEFAULT 0,
    total_assignments INTEGER NOT NULL DEFAULT 0,
    has_assignment_grade BOOLEAN NOT NULL DEFAULT FALSE,
    late_submission_rate DOUBLE PRECISION NOT NULL DEFAULT 0,
    assignment_avg_score DOUBLE PRECISION NOT NULL DEFAULT 0,
    has_been_evaluated BOOLEAN NOT NULL DEFAULT FALSE,
    risk_probability DOUBLE PRECISION NOT NULL DEFAULT 0,
    model_risk_level INTEGER NOT NULL DEFAULT 0,
    follow_up_level INTEGER NOT NULL DEFAULT 0,
    top_risk_factor VARCHAR(500) NOT NULL DEFAULT '',
    evaluated_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW()
);
CREATE INDEX IF NOT EXISTS ix_student_risks_level ON public.student_risks(model_risk_level, risk_probability DESC);
COMMENT ON TABLE public.student_risks IS 'Kết quả dự báo nguy cơ học vụ AI (GNN) và chỉ số học tập tổng hợp của từng sinh viên';

CREATE TABLE IF NOT EXISTS public.users (
    id SERIAL PRIMARY KEY,
    username VARCHAR(80) NOT NULL UNIQUE,
    password_hash VARCHAR(512) NOT NULL,
    display_name VARCHAR(200) NOT NULL,
    email VARCHAR(200) NOT NULL DEFAULT '',
    role VARCHAR(30) NOT NULL CHECK (role IN ('Admin', 'Advisor', 'Student')),
    student_id INTEGER NULL UNIQUE REFERENCES public.students(id) ON DELETE CASCADE,
    created_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW()
);
COMMENT ON TABLE public.users IS 'Tài khoản đăng nhập và phân quyền hệ thống (Admin, Advisor, Student)';

CREATE TABLE IF NOT EXISTS public.class_advisors (
    username VARCHAR(80) NOT NULL REFERENCES public.users(username) ON UPDATE CASCADE ON DELETE CASCADE,
    class_name VARCHAR(40) NOT NULL REFERENCES public.classes(class_name) ON UPDATE CASCADE ON DELETE CASCADE,
    PRIMARY KEY (username, class_name)
);
CREATE INDEX IF NOT EXISTS ix_class_advisors_class_name ON public.class_advisors(class_name);
COMMENT ON TABLE public.class_advisors IS 'Phân công giảng viên / cố vấn học tập phụ trách từng lớp';

CREATE TABLE IF NOT EXISTS public.class_sessions (
    id SERIAL PRIMARY KEY,
    term VARCHAR(40) NOT NULL DEFAULT 'current',
    class_name VARCHAR(40) NOT NULL REFERENCES public.classes(class_name) ON UPDATE CASCADE ON DELETE CASCADE,
    week INTEGER NOT NULL,
    session_number INTEGER NOT NULL,
    created_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW(),
    UNIQUE (term, class_name, week, session_number)
);
COMMENT ON TABLE public.class_sessions IS 'Danh mục các buổi học tổ chức điểm danh của từng lớp';

CREATE TABLE IF NOT EXISTS public.attendance (
    id SERIAL PRIMARY KEY,
    session_id INTEGER NOT NULL REFERENCES public.class_sessions(id) ON DELETE CASCADE,
    student_id INTEGER NOT NULL REFERENCES public.students(id) ON DELETE CASCADE,
    credit DOUBLE PRECISION NOT NULL CHECK (credit >= 0 AND credit <= 1),
    is_late BOOLEAN NOT NULL DEFAULT FALSE,
    UNIQUE (session_id, student_id)
);
CREATE INDEX IF NOT EXISTS ix_attendance_student_id ON public.attendance(student_id);
COMMENT ON TABLE public.attendance IS 'Điểm chuyên cần chi tiết của sinh viên theo buổi học (1.0: có mặt, 0.5: đi muộn, 0.0: vắng)';

CREATE TABLE IF NOT EXISTS public.assignments (
    id SERIAL PRIMARY KEY,
    term VARCHAR(40) NOT NULL DEFAULT 'current',
    class_name VARCHAR(40) NOT NULL REFERENCES public.classes(class_name) ON UPDATE CASCADE ON DELETE CASCADE,
    week INTEGER NOT NULL,
    session_number INTEGER NOT NULL,
    title VARCHAR(150) NOT NULL,
    created_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW(),
    UNIQUE (term, class_name, week, session_number, title)
);
COMMENT ON TABLE public.assignments IS 'Danh mục đầu bài tập LMS và bài kiểm tra định kỳ của từng lớp';

CREATE TABLE IF NOT EXISTS public.grades (
    id SERIAL PRIMARY KEY,
    assignment_id INTEGER NOT NULL REFERENCES public.assignments(id) ON DELETE CASCADE,
    student_id INTEGER NOT NULL REFERENCES public.students(id) ON DELETE CASCADE,
    score NUMERIC(5,2) NOT NULL CHECK (score >= 0 AND score <= 10),
    submitted BOOLEAN NOT NULL DEFAULT TRUE,
    is_late BOOLEAN NOT NULL DEFAULT FALSE,
    updated_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW(),
    UNIQUE (assignment_id, student_id)
);
CREATE INDEX IF NOT EXISTS ix_grades_student_id ON public.grades(student_id);
COMMENT ON TABLE public.grades IS 'Điểm số, trạng thái nộp bài và trễ hạn của từng sinh viên';

CREATE TABLE IF NOT EXISTS public.interventions (
    id SERIAL PRIMARY KEY,
    student_id INTEGER NOT NULL REFERENCES public.students(id) ON DELETE CASCADE,
    advisor_name VARCHAR(150) NOT NULL,
    advisor_role VARCHAR(50) NOT NULL,
    due_date DATE NULL,
    student_commitment TEXT NULL,
    student_responded_at TIMESTAMP WITHOUT TIME ZONE NULL,
    status VARCHAR(40) NOT NULL,
    action_type VARCHAR(150) NOT NULL,
    advisor_notes TEXT NOT NULL,
    warning_content TEXT NULL,
    created_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW(),
    warning_baseline DOUBLE PRECISION NULL,
    risk_after DOUBLE PRECISION NULL,
    risk_delta DOUBLE PRECISION NULL,
    reply_code_hash VARCHAR(128) NULL,
    follow_up_level INTEGER NOT NULL DEFAULT 0,
    reviewed_at TIMESTAMP WITHOUT TIME ZONE NULL,
    review_note TEXT NULL
);
CREATE INDEX IF NOT EXISTS ix_interventions_student_id ON public.interventions(student_id);
COMMENT ON TABLE public.interventions IS 'Nhật ký cảnh báo sớm qua Email, cam kết sinh viên và theo dõi sau can thiệp';

ALTER TABLE public.classes ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.students ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.student_risks ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.users ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.class_advisors ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.class_sessions ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.attendance ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.assignments ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.grades ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.interventions ENABLE ROW LEVEL SECURITY;
