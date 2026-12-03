namespace GNN_EduGuard.Models
{
    public enum RiskLevel
    {
        Unassessed = -1,
        Safe = 0,       // An toàn (< 40%)
        Moderate = 1,   // Nguy cơ vừa (40% - 69%)
        HighRisk = 2    // Nguy cơ cao (>= 70%)
    }

    public class Student
    {
        public bool IsImported { get; set; }
        public bool HasBeenEvaluated { get; set; }
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public bool IsUnassessed => IsImported && !HasBeenEvaluated;
        public bool HasPreviousGpa { get; set; } = true;
        public bool HasLatestSemesterGpa { get; set; } = true;
        public bool HasAssignmentGrade { get; set; } = true;

        public int Id { get; set; }
        public string StudentCode { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string ClassName { get; set; } = string.Empty;
        public string Gender { get; set; } = string.Empty;
        public int Age { get; set; }

        // GpaBefore = Trung bình cộng GPA tất cả các kỳ trước; LatestSemesterGpa = GPA kỳ gần nhất
        public double GpaBefore { get; set; }
        public double LatestSemesterGpa { get; set; }

        public int CompletedAssignments { get; set; } = 6;
        public int TotalAssignments { get; set; } = 6;
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public int MissingAssignments => Math.Max(0, TotalAssignments - CompletedAssignments);
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public double SubmissionRate => TotalAssignments > 0 ? Math.Round((double)CompletedAssignments / TotalAssignments, 3) : 1.0;
        public double LateSubmissionRate { get; set; } // 0.0 - 1.0 (0% - 100%)
        public double AssignmentAverageScore { get; set; } // Thang 100 dùng cho mô hình (vắng KT / chưa nộp = 0)
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public int AssignmentGrade => (int)Math.Round(AssignmentAverageScore / 10, MidpointRounding.AwayFromZero);
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public double AssignmentScore10 => Math.Round(AssignmentAverageScore / 10.0, 2);

        // Class Attendance Metrics (Điểm danh 9 buổi: Có mặt = 1.0, Đi muộn = 0.5 [-0.5], Vắng = 0.0)
        public double AttendedSessions { get; set; } = 9;
        public int TotalSessions { get; set; } = 9;
        public int LateSessions { get; set; }
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public double AbsentSessions => Math.Round(Math.Max(0, TotalSessions - AttendedSessions), 2);
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public double AttendanceRate => TotalSessions > 0 ? Math.Round(AttendedSessions / TotalSessions, 3) : 1.0;
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public bool IsExamBanRisk => TotalSessions > 0 && (AbsentSessions >= 2.0 || AttendanceRate < 0.80);

        // GNN & Logistic Outcome Inference Outputs (hoạt động ngay từ Buổi 1 khi có điểm danh hoặc điểm KT/LMS)
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public WarningOutcomes? OutcomeRisks => HasPreviousGpa && (TotalSessions > 0 || HasAssignmentGrade)
            ? WarningOutcomes.From(this)
            : null;

        public double RiskProbability { get; set; } // 0.0 - 1.0
        private RiskLevel modelLevel;
        public RiskLevel PersistedModelLevel
        {
            get => modelLevel;
            set => modelLevel = value;
        }
        public RiskLevel FollowUpLevel { get; set; }
        [System.ComponentModel.DataAnnotations.Schema.NotMapped]
        public RiskLevel RiskLevel
        {
            get => IsUnassessed ? RiskLevel.Unassessed : (modelLevel > FollowUpLevel ? modelLevel : FollowUpLevel);
            set => modelLevel = value;
        }
        public string TopRiskFactor { get; set; } = string.Empty;
        public DateTime LastEvaluatedAt { get; set; } = DateTime.Now;
    }
}
