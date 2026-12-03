using Microsoft.EntityFrameworkCore;
using GNN_EduGuard.Models;
using GNN_EduGuard.Models.Entities;

namespace GNN_EduGuard.Data
{
    public class ApplicationDbContext : DbContext
    {
        public static string ActiveSchema { get; set; } = "public";

        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
            : base(options)
        {
        }

        public DbSet<ClassRoomEntity> ClassRooms { get; set; } = null!;
        public DbSet<StudentProfileEntity> Students { get; set; } = null!;
        public DbSet<StudentRiskEntity> StudentRisks { get; set; } = null!;
        public DbSet<UserAccountEntity> UserAccounts { get; set; } = null!;
        public DbSet<AdvisorClassEntity> AdvisorClasses { get; set; } = null!;
        public DbSet<AttendanceSessionEntity> AttendanceSessions { get; set; } = null!;
        public DbSet<AttendanceRecordEntity> AttendanceRecords { get; set; } = null!;
        public DbSet<AssignmentEntity> Assignments { get; set; } = null!;
        public DbSet<StudentGradeEntity> Grades { get; set; } = null!;
        public DbSet<InterventionLog> InterventionLogs { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            var schema = ActiveSchema;

            // 1. classes: Danh mục lớp học
            modelBuilder.Entity<ClassRoomEntity>(b =>
            {
                b.ToTable("classes", schema);
                b.HasKey(x => x.Id);
                b.Property(x => x.Id).HasColumnName("id");
                b.Property(x => x.ClassName).HasColumnName("class_name").HasMaxLength(40).IsRequired();
                b.Property(x => x.CreatedAt).HasColumnName("created_at");
                b.HasIndex(x => x.ClassName).IsUnique();
            });

            // 2. students: Hồ sơ gốc sinh viên & GPA đầu vào
            modelBuilder.Entity<StudentProfileEntity>(b =>
            {
                b.ToTable("students", schema);
                b.HasKey(x => x.Id);
                b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
                b.Property(x => x.StudentCode).HasColumnName("student_code").HasMaxLength(50).IsRequired();
                b.Property(x => x.FullName).HasColumnName("full_name").HasMaxLength(200).IsRequired();
                b.Property(x => x.Email).HasColumnName("email").HasMaxLength(200);
                b.Property(x => x.ClassName).HasColumnName("class_name").HasMaxLength(40).IsRequired();
                b.Property(x => x.Gender).HasColumnName("gender").HasMaxLength(20);
                b.Property(x => x.Age).HasColumnName("age");
                b.Property(x => x.GpaCumulative).HasColumnName("gpa_cumulative");
                b.Property(x => x.GpaLatest).HasColumnName("gpa_latest");
                b.Property(x => x.HasPreviousGpa).HasColumnName("has_previous_gpa");
                b.Property(x => x.HasLatestGpa).HasColumnName("has_latest_gpa");
                b.Property(x => x.IsImported).HasColumnName("is_imported");

                b.HasOne(x => x.Risk)
                 .WithOne(r => r.Student)
                 .HasForeignKey<StudentRiskEntity>(r => r.StudentId)
                 .OnDelete(DeleteBehavior.Cascade);

                b.HasIndex(x => x.StudentCode).IsUnique();
                b.HasIndex(x => x.ClassName);
            });

            // 3. student_risks: Kết quả dự báo nguy cơ AI (GNN) & tiến độ tổng hợp (1-1 với students)
            modelBuilder.Entity<StudentRiskEntity>(b =>
            {
                b.ToTable("student_risks", schema);
                b.HasKey(x => x.StudentId);
                b.Property(x => x.StudentId).HasColumnName("student_id").ValueGeneratedNever();
                b.Property(x => x.AttendedSessions).HasColumnName("attended_sessions");
                b.Property(x => x.TotalSessions).HasColumnName("total_sessions");
                b.Property(x => x.LateSessions).HasColumnName("late_sessions");
                b.Property(x => x.CompletedAssignments).HasColumnName("completed_assignments");
                b.Property(x => x.TotalAssignments).HasColumnName("total_assignments");
                b.Property(x => x.HasAssignmentGrade).HasColumnName("has_assignment_grade");
                b.Property(x => x.LateSubmissionRate).HasColumnName("late_submission_rate");
                b.Property(x => x.AssignmentAvgScore).HasColumnName("assignment_avg_score");
                b.Property(x => x.HasBeenEvaluated).HasColumnName("has_been_evaluated");
                b.Property(x => x.RiskProbability).HasColumnName("risk_probability");
                b.Property(x => x.ModelRiskLevel).HasColumnName("model_risk_level").HasConversion<int>();
                b.Property(x => x.FollowUpLevel).HasColumnName("follow_up_level").HasConversion<int>();
                b.Property(x => x.TopRiskFactor).HasColumnName("top_risk_factor").HasMaxLength(500);
                b.Property(x => x.EvaluatedAt).HasColumnName("evaluated_at");
            });

            // 4. users: Tài khoản đăng nhập & phân quyền RBAC
            modelBuilder.Entity<UserAccountEntity>(b =>
            {
                b.ToTable("users", schema);
                b.HasKey(x => x.Id);
                b.Property(x => x.Id).HasColumnName("id");
                b.Property(x => x.Username).HasColumnName("username").HasMaxLength(80).IsRequired();
                b.Property(x => x.PasswordHash).HasColumnName("password_hash").HasMaxLength(512).IsRequired();
                b.Property(x => x.DisplayName).HasColumnName("display_name").HasMaxLength(200).IsRequired();
                b.Property(x => x.Email).HasColumnName("email").HasMaxLength(200);
                b.Property(x => x.Role).HasColumnName("role").HasMaxLength(30).IsRequired();
                b.Property(x => x.StudentId).HasColumnName("student_id");
                b.Property(x => x.CreatedAt).HasColumnName("created_at");
                b.HasIndex(x => x.Username).IsUnique();
                b.HasIndex(x => x.StudentId).IsUnique();
            });

            // 5. class_advisors: Phân công giảng viên / cố vấn phụ trách lớp
            modelBuilder.Entity<AdvisorClassEntity>(b =>
            {
                b.ToTable("class_advisors", schema);
                b.HasKey(x => new { x.Username, x.ClassName });
                b.Property(x => x.Username).HasColumnName("username").HasMaxLength(80);
                b.Property(x => x.ClassName).HasColumnName("class_name").HasMaxLength(40);
            });

            // 6. class_sessions: Danh mục buổi học tổ chức điểm danh của lớp
            modelBuilder.Entity<AttendanceSessionEntity>(b =>
            {
                b.ToTable("class_sessions", schema);
                b.HasKey(x => x.Id);
                b.Property(x => x.Id).HasColumnName("id");
                b.Property(x => x.Term).HasColumnName("term").HasMaxLength(40).IsRequired();
                b.Property(x => x.ClassName).HasColumnName("class_name").HasMaxLength(40).IsRequired();
                b.Property(x => x.Week).HasColumnName("week");
                b.Property(x => x.SessionNumber).HasColumnName("session_number");
                b.Property(x => x.CreatedAt).HasColumnName("created_at");
                b.HasMany(x => x.Records)
                 .WithOne(r => r.Session)
                 .HasForeignKey(r => r.SessionId)
                 .OnDelete(DeleteBehavior.Cascade);
                b.HasIndex(x => new { x.Term, x.ClassName, x.Week, x.SessionNumber }).IsUnique();
            });

            // 7. attendance: Điểm chuyên cần chi tiết từng sinh viên theo buổi học
            modelBuilder.Entity<AttendanceRecordEntity>(b =>
            {
                b.ToTable("attendance", schema);
                b.HasKey(x => x.Id);
                b.Property(x => x.Id).HasColumnName("id");
                b.Property(x => x.SessionId).HasColumnName("session_id");
                b.Property(x => x.StudentId).HasColumnName("student_id");
                b.Property(x => x.Credit).HasColumnName("credit");
                b.Property(x => x.IsLate).HasColumnName("is_late");
                b.HasIndex(x => new { x.SessionId, x.StudentId }).IsUnique();
                b.HasIndex(x => x.StudentId);
            });

            // 8. assignments: Danh mục đầu bài tập LMS & bài kiểm tra của lớp
            modelBuilder.Entity<AssignmentEntity>(b =>
            {
                b.ToTable("assignments", schema);
                b.HasKey(x => x.Id);
                b.Property(x => x.Id).HasColumnName("id");
                b.Property(x => x.Term).HasColumnName("term").HasMaxLength(40).IsRequired();
                b.Property(x => x.ClassName).HasColumnName("class_name").HasMaxLength(40).IsRequired();
                b.Property(x => x.Week).HasColumnName("week");
                b.Property(x => x.SessionNumber).HasColumnName("session_number");
                b.Property(x => x.Title).HasColumnName("title").HasMaxLength(150).IsRequired();
                b.Property(x => x.CreatedAt).HasColumnName("created_at");
                b.HasMany(x => x.Grades)
                 .WithOne(g => g.Assignment)
                 .HasForeignKey(g => g.AssignmentId)
                 .OnDelete(DeleteBehavior.Cascade);
                b.HasIndex(x => new { x.Term, x.ClassName, x.Week, x.SessionNumber, x.Title }).IsUnique();
            });

            // 9. grades: Điểm số, trạng thái nộp bài & trễ hạn của từng sinh viên
            modelBuilder.Entity<StudentGradeEntity>(b =>
            {
                b.ToTable("grades", schema);
                b.HasKey(x => x.Id);
                b.Property(x => x.Id).HasColumnName("id");
                b.Property(x => x.AssignmentId).HasColumnName("assignment_id");
                b.Property(x => x.StudentId).HasColumnName("student_id");
                b.Property(x => x.Score).HasColumnName("score").HasPrecision(5, 2);
                b.Property(x => x.Submitted).HasColumnName("submitted");
                b.Property(x => x.IsLate).HasColumnName("is_late");
                b.Property(x => x.UpdatedAt).HasColumnName("updated_at");
                b.HasIndex(x => new { x.AssignmentId, x.StudentId }).IsUnique();
                b.HasIndex(x => x.StudentId);
            });

            // 10. interventions: Nhật ký cảnh báo sớm, cam kết sinh viên & can thiệp cố vấn
            modelBuilder.Entity<InterventionLog>(b =>
            {
                b.ToTable("interventions", schema);
                b.HasKey(x => x.Id);
                b.Property(x => x.Id).HasColumnName("id");
                b.Property(x => x.StudentId).HasColumnName("student_id");
                b.Property(x => x.AdvisorName).HasColumnName("advisor_name").HasMaxLength(150);
                b.Property(x => x.AdvisorRole).HasColumnName("advisor_role").HasMaxLength(50);
                b.Property(x => x.DueDate).HasColumnName("due_date");
                b.Property(x => x.StudentCommitment).HasColumnName("student_commitment");
                b.Property(x => x.StudentRespondedAt).HasColumnName("student_responded_at");
                b.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(40);
                b.Property(x => x.ActionType).HasColumnName("action_type").HasMaxLength(150);
                b.Property(x => x.AdvisorNotes).HasColumnName("advisor_notes");
                b.Property(x => x.WarningContent).HasColumnName("warning_content");
                b.Property(x => x.CreatedAt).HasColumnName("created_at");
                b.Property(x => x.WarningBaseline).HasColumnName("warning_baseline");
                b.Property(x => x.RiskAfter).HasColumnName("risk_after");
                b.Property(x => x.RiskDelta).HasColumnName("risk_delta");
                b.Property(x => x.ReplyCodeHash).HasColumnName("reply_code_hash").HasMaxLength(128);
                b.Property(x => x.FollowUpLevel).HasColumnName("follow_up_level").HasConversion<int>();
                b.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");
                b.Property(x => x.ReviewNote).HasColumnName("review_note");
                b.HasIndex(x => x.StudentId);
            });
        }
    }
}
