using GNN_EduGuard.Data;
using GNN_EduGuard.Models;
using GNN_EduGuard.Models.Entities;
using GNN_EduGuard.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace GNN_EduGuard.Services
{
    public class MockStudentService : IStudentService
    {
        private readonly object _lock = new();
        private readonly IDbContextFactory<ApplicationDbContext> _dbFactory;
        private readonly List<Student> _students;

        private readonly InterventionStore interventions;
        private readonly AssignmentGradeStore grades;
        private readonly WeeklyAttendanceStore attendance;

        public MockStudentService(
            IDbContextFactory<ApplicationDbContext> dbFactory,
            InterventionStore interventions,
            AssignmentGradeStore grades,
            WeeklyAttendanceStore attendance)
        {
            _dbFactory = dbFactory;
            this.interventions = interventions;
            this.grades = grades;
            this.attendance = attendance;

            using var db = _dbFactory.CreateDbContext();
            _students = db.Students
                .AsNoTracking()
                .Include(s => s.Risk)
                .OrderBy(s => s.Id)
                .Select(s => s.ToDomainStudent())
                .ToList();

            UserAccountStore.EnsureStudentAccounts(_students);

            var evaluatedOnBoot = new List<Student>();
            foreach (var student in _students)
            {
                bool wasUnassessed = student.IsUnassessed;
                RefreshAcademicRecordInMemory(student);
                student.FollowUpLevel = interventions.Read(student.Id)
                    .FirstOrDefault(InterventionStore.IsDeliveredWarning)?.FollowUpLevel ?? RiskLevel.Safe;
                if (wasUnassessed && !student.IsUnassessed)
                {
                    evaluatedOnBoot.Add(student);
                }
            }

            // Persist initial computed evaluations to student_risks table once on boot
            if (evaluatedOnBoot.Count > 0)
            {
                using var writeDb = _dbFactory.CreateDbContext();
                UpsertStudentRisks(writeDb, evaluatedOnBoot);
                writeDb.SaveChanges();
            }
        }

        private static void UpsertStudentRisks(ApplicationDbContext db, IReadOnlyCollection<Student> targets)
        {
            if (targets.Count == 0) return;
            var ids = targets.Select(s => s.Id).ToList();
            var existingIds = db.StudentRisks
                .AsNoTracking()
                .Where(r => ids.Contains(r.StudentId))
                .Select(r => r.StudentId)
                .ToHashSet();

            foreach (var s in targets)
            {
                var riskEntity = StudentRiskEntity.FromDomain(s);
                if (existingIds.Contains(s.Id))
                    db.StudentRisks.Update(riskEntity);
                else
                    db.StudentRisks.Add(riskEntity);
            }
        }

        private static async Task UpsertStudentRisksAsync(ApplicationDbContext db, IReadOnlyCollection<Student> targets)
        {
            if (targets.Count == 0) return;
            var ids = targets.Select(s => s.Id).ToList();
            var existingIds = (await db.StudentRisks
                .AsNoTracking()
                .Where(r => ids.Contains(r.StudentId))
                .Select(r => r.StudentId)
                .ToListAsync())
                .ToHashSet();

            foreach (var s in targets)
            {
                var riskEntity = StudentRiskEntity.FromDomain(s);
                if (existingIds.Contains(s.Id))
                    db.StudentRisks.Update(riskEntity);
                else
                    db.StudentRisks.Add(riskEntity);
            }
        }

        private static void UpdateProfileAndRisks(ApplicationDbContext db, IReadOnlyCollection<Student> updatedStudents)
        {
            if (updatedStudents.Count == 0) return;
            foreach (var s in updatedStudents)
            {
                db.Students.Update(StudentProfileEntity.FromDomain(s));
            }
            UpsertStudentRisks(db, updatedStudents);
        }

        public string ImportRoster(IFormFile? workbook, System.Security.Claims.ClaimsPrincipal user, string? targetClassName = null)
        {
            var entries = AttendanceWorkbook.ReadRoster(workbook, targetClassName);
            var assigned = user.GetAssignedClasses();
            if (!user.IsInRole("Admin") && (!user.IsInRole("Advisor") || entries.Any(e => !assigned.Contains(e.ClassName))))
                throw new UnauthorizedAccessException("Danh sách chứa lớp nằm ngoài phạm vi giảng viên được phân công phụ trách.");

            lock (_lock)
            {
                var comparer = StringComparer.OrdinalIgnoreCase;
                var known = _students.ToDictionary(s => s.StudentCode, comparer);
                var classes = UserAccountStore.GetAllClasses(_students).Concat(assigned).Distinct(comparer).ToDictionary(c => c, comparer);
                var newStudents = new List<Student>();
                var updatedStudents = new List<Student>();
                int nextId = _students.Count > 0 ? _students.Max(s => s.Id) : 0;

                foreach (var row in entries)
                {
                    var cleanCls = UserAccountStore.NormalizeClassName(row.ClassName);
                    if (known.TryGetValue(row.StudentCode, out var existing))
                    {
                        if (!comparer.Equals(cleanCls, existing.ClassName))
                            throw new InvalidDataException($"MSSV {row.StudentCode} đã thuộc lớp {existing.ClassName}, không thể thêm trùng sang lớp {cleanCls}.");

                        bool rowUpdated = false;
                        if (row.FullName.Length > 0 && existing.FullName != row.FullName)
                        {
                            existing.FullName = row.FullName;
                            rowUpdated = true;
                        }
                        if (row.Email.Length > 0 && existing.Email != row.Email)
                        {
                            existing.Email = row.Email;
                            rowUpdated = true;
                        }
                        if (row.PreviousGpa.HasValue && (!existing.HasPreviousGpa || Math.Abs(existing.GpaBefore - row.PreviousGpa.Value) > 1e-6))
                        {
                            existing.GpaBefore = row.PreviousGpa.Value;
                            existing.HasPreviousGpa = true;
                            rowUpdated = true;
                        }
                        var latVal = row.LatestSemesterGpa ?? row.PreviousGpa;
                        if (latVal.HasValue && (!existing.HasLatestSemesterGpa || Math.Abs(existing.LatestSemesterGpa - latVal.Value) > 1e-6))
                        {
                            existing.LatestSemesterGpa = latVal.Value;
                            existing.HasLatestSemesterGpa = true;
                            rowUpdated = true;
                        }

                        if (rowUpdated)
                        {
                            RefreshAcademicRecordInMemory(existing);
                            updatedStudents.Add(existing);
                        }
                        continue;
                    }

                    classes.TryAdd(cleanCls, cleanCls);
                    var entry = row with { Id = checked(++nextId), ClassName = classes[cleanCls] };
                    var svEntity = entry.ToStudent();
                    newStudents.Add(svEntity);
                    known.Add(svEntity.StudentCode, svEntity);
                }

                if (newStudents.Count > 0 || updatedStudents.Count > 0)
                {
                    if (newStudents.Count > 0)
                    {
                        UserAccountStore.RegisterClasses(newStudents.Select(a => a.ClassName));
                    }

                    using (var db = _dbFactory.CreateDbContext())
                    {
                        if (newStudents.Count > 0)
                        {
                            db.Students.AddRange(newStudents.Select(StudentProfileEntity.FromDomain));
                            db.StudentRisks.AddRange(newStudents.Select(StudentRiskEntity.FromDomain));
                        }
                        if (updatedStudents.Count > 0)
                        {
                            UpdateProfileAndRisks(db, updatedStudents);
                        }
                        db.SaveChanges();
                    }

                    if (newStudents.Count > 0)
                    {
                        _students.AddRange(newStudents);
                    }
                    UserAccountStore.EnsureStudentAccounts(_students);
                }

                var skipped = entries.Count - newStudents.Count - updatedStudents.Count;
                var accountNote = newStudents.Count > 0
                    ? " Tài khoản mặc định (tên đăng nhập và mật khẩu là MSSV) đã được tạo tự động."
                    : string.Empty;
                return updatedStudents.Count > 0
                    ? $"Đã thêm {newStudents.Count} sinh viên, cập nhật thông tin Email/GPA cho {updatedStudents.Count} sinh viên, bỏ qua {skipped} dòng giữ nguyên.{accountNote}"
                    : $"Đã thêm {newStudents.Count} sinh viên. Bỏ qua {skipped} dòng trùng.{accountNote}";
            }
        }

        public void RefreshAcademicRecord(Student student)
        {
            lock (_lock)
            {
                bool wasImported = student.IsImported;
                RefreshAcademicRecordInMemory(student);
                using var db = _dbFactory.CreateDbContext();
                if (wasImported != student.IsImported)
                {
                    db.Students.Update(StudentProfileEntity.FromDomain(student));
                }
                UpsertStudentRisks(db, [student]);
                db.SaveChanges();
            }
        }

        private void RefreshAcademicRecordInMemory(Student student)
        {
            var progress = attendance.Read(student.Id);
            var marks = grades.Read(student.Id);
            var completion = grades.ReadCompletion(student.Id, student.ClassName, student.CompletedAssignments, student.TotalAssignments);

            student.CompletedAssignments = completion.Completed;
            student.TotalAssignments = completion.Total;
            student.HasAssignmentGrade = marks.Count > 0;

            if (marks.Count > 0)
            {
                student.AssignmentAverageScore = Math.Round((double)(10m * marks.Average(m => m.Score)), 2);
                student.LateSubmissionRate = grades.ReadLateRate(student.Id);
            }

            if (progress.Held > 0)
            {
                student.TotalSessions = progress.Held;
                student.AttendedSessions = progress.Present;
                student.LateSessions = progress.LateCount;
            }
            else if (student.IsImported)
            {
                student.TotalSessions = 0;
                student.AttendedSessions = 0;
                student.LateSessions = 0;
            }

            if (progress.Held > 0 || marks.Count > 0)
            {
                ApplyLiveRiskFallback(student);
            }
        }

        public static RiskLevel ClassifyRisk(double probability)
        {
            if (probability >= 0.70) return RiskLevel.HighRisk;
            if (probability >= 0.40) return RiskLevel.Moderate;
            return RiskLevel.Safe;
        }

        public void SyncStudentPrediction(
            int id,
            double riskProb,
            string? topReason = null,
            double? attendedSessions = null,
            int? totalSessions = null)
        {
            Student? snapshotToPersist = null;
            bool wasImported = false;
            lock (_lock)
            {
                var student = _students.FirstOrDefault(s => s.Id == id);
                if (student != null)
                {
                    wasImported = student.IsImported;
                    if (totalSessions.HasValue && totalSessions.Value > 0)
                    {
                        student.TotalSessions = totalSessions.Value;
                    }
                    if (attendedSessions.HasValue)
                    {
                        student.AttendedSessions = Math.Clamp(attendedSessions.Value, 0, Math.Max(1, student.TotalSessions));
                    }
                    student.HasBeenEvaluated = true;
                    student.IsImported = false;
                    student.RiskProbability = Math.Round(Math.Clamp(riskProb, 0.0, 1.0), 4);
                    student.RiskLevel = ClassifyRisk(student.RiskProbability);
                    if (!string.IsNullOrWhiteSpace(topReason))
                    {
                        student.TopRiskFactor = topReason;
                    }
                    student.LastEvaluatedAt = DateTime.Now;
                    snapshotToPersist = student;
                }
            }

            if (snapshotToPersist != null)
            {
                using var db = _dbFactory.CreateDbContext();
                if (wasImported)
                {
                    db.Students.Update(StudentProfileEntity.FromDomain(snapshotToPersist));
                }
                UpsertStudentRisks(db, [snapshotToPersist]);
                db.SaveChanges();
                interventions.UpdateOutcomeSnapshot(id, snapshotToPersist.RiskProbability);
            }
        }

        private static void ApplyLiveRiskFallback(Student student)
        {
            double attRate = student.TotalSessions > 0 ? student.AttendanceRate : 1.0;
            bool guaranteedBan = student.AbsentSessions >= 2.0 || (student.TotalSessions >= 5 && attRate < 0.80);
            bool earlyAttWarn = !guaranteedBan && (student.AbsentSessions >= 1.0 || attRate < 0.80);

            double attRisk = Math.Max(0, 0.88 - attRate) * 0.55
                + (guaranteedBan ? 0.22 : (earlyAttWarn ? 0.12 : 0.0));

            double score100 = student.HasAssignmentGrade ? student.AssignmentAverageScore : 68.0;
            double scoreRisk = Math.Max(0, 72.0 - score100) / 115.0 + student.LateSubmissionRate * 0.18
                + (student.MissingAssignments > 0 && student.TotalAssignments > 0
                    ? 0.12 * ((double)student.MissingAssignments / student.TotalAssignments)
                    : 0.0);

            double cumGpa = student.HasPreviousGpa ? student.GpaBefore : 2.60;
            double latGpa = student.HasLatestSemesterGpa ? student.LatestSemesterGpa : cumGpa;
            double gpaDrop = Math.Max(0, cumGpa - latGpa);
            double gpaRisk = Math.Max(0, 2.50 - latGpa) * 0.16 + Math.Max(0, 2.50 - cumGpa) * 0.12 + gpaDrop * 0.10;

            double newProb = Math.Clamp(0.10 + attRisk + scoreRisk + gpaRisk, 0.04, 0.98);
            student.HasBeenEvaluated = true;
            student.IsImported = false;
            student.RiskProbability = Math.Round(newProb, 3);
            student.RiskLevel = ClassifyRisk(student.RiskProbability);

            var attFmt = AttendanceProgress.FormatNum(student.AttendedSessions);
            var absFmt = AttendanceProgress.FormatNum(student.AbsentSessions);

            if (student.IsExamBanRisk && student.TotalSessions > 0)
            {
                student.TopRiskFactor = $"Mất {absFmt}/{student.TotalSessions} buổi (chuyên cần {(int)Math.Round(attRate * 100)}% < 80% quy định dự thi)";
            }
            else if (student.HasAssignmentGrade && student.AssignmentAverageScore < 50)
            {
                student.TopRiskFactor = $"Điểm TB kiểm tra & bài tập thấp ({student.AssignmentScore10:0.##}/10, đã tính 0đ bài vắng/chưa nộp)";
            }
            else if (latGpa < 2.0 || cumGpa < 2.0)
            {
                student.TopRiskFactor = $"GPA đầu vào thấp (TB các kỳ {cumGpa:F2}/4 · Kỳ gần nhất {latGpa:F2}/4)";
            }
            else if (student.AbsentSessions >= 0.5 && student.TotalSessions > 0)
            {
                student.TopRiskFactor = $"Điểm chuyên cần {attFmt}/{student.TotalSessions} buổi (mất {absFmt} buổi do đi muộn/vắng)";
            }
            else
            {
                student.TopRiskFactor = student.TotalSessions > 0
                    ? $"Điểm danh {attFmt}/{student.TotalSessions} buổi ({(int)Math.Round(attRate * 100)}%) · Tiến độ ổn định"
                    : "Đã cập nhật điểm học tập";
            }
            student.LastEvaluatedAt = DateTime.Now;
        }

        public Task<DashboardViewModel> GetDashboardDataAsync()
        {
            lock (_lock)
            {
                var cl = interventions.ComputeClosedLoopStats(_students);
                var vm = new DashboardViewModel
                {
                    TotalStudents = _students.Count,
                    HighRiskCount = _students.Count(s => s.RiskLevel == RiskLevel.HighRisk),
                    ModerateRiskCount = _students.Count(s => s.RiskLevel == RiskLevel.Moderate),
                    SafeCount = _students.Count(s => s.RiskLevel == RiskLevel.Safe),
                    TotalInterventionsCount = cl.TotalLogs,
                    IntervenedStudentsCount = cl.IntervenedStudents,
                    ImprovedAfterInterventionCount = cl.ImprovedStudents,
                    AvgRiskReductionPercent = cl.AvgReductionPct,
                    TopHighRiskStudents = _students
                        .Where(s => s.RiskLevel == RiskLevel.HighRisk)
                        .OrderByDescending(s => s.RiskProbability)
                        .ToList(),
                    RecentEvaluatedStudents = _students
                        .Where(s => !s.IsUnassessed)
                        .OrderByDescending(s => s.LastEvaluatedAt)
                        .Take(5)
                        .ToList()
                };
                return Task.FromResult(vm);
            }
        }

        public Task<List<Student>> GetAllStudentsAsync(string? search = null, RiskLevel? riskFilter = null)
        {
            lock (_lock)
            {
                var query = _students.AsQueryable();

                if (!string.IsNullOrWhiteSpace(search))
                {
                    var s = search.Trim().ToLower();
                    query = query.Where(x => x.FullName.ToLower().Contains(s) ||
                                             x.StudentCode.ToLower().Contains(s) ||
                                             x.ClassName.ToLower().Contains(s));
                }

                if (riskFilter.HasValue)
                {
                    query = query.Where(x => x.RiskLevel == riskFilter.Value);
                }

                return Task.FromResult(query.OrderByDescending(x => x.RiskProbability).ToList());
            }
        }

        public Task<Student?> GetStudentByIdAsync(int id)
        {
            lock (_lock)
            {
                return Task.FromResult(_students.FirstOrDefault(s => s.Id == id));
            }
        }

        public List<InterventionLog> EnrichLogs(Student student, List<InterventionLog> logs)
        {
            foreach (var log in logs)
            {
                if (string.IsNullOrWhiteSpace(log.WarningContent) && InterventionStore.IsDeliveredWarning(log))
                {
                    log.WarningContent = GmailSmtpEmailService.FormatWarningSnapshot(
                        student,
                        attendance,
                        grades,
                        log.WarningBaseline,
                        historical: true);
                }
            }
            return logs;
        }

        public async Task<RiskPredictionDetail?> GetStudentRiskDetailAsync(int id)
        {
            var student = await GetStudentByIdAsync(id);
            if (student == null) return null;

            var detail = new RiskPredictionDetail
            {
                Student = student,
                InterventionHistory = EnrichLogs(student, interventions.Read(id))
            };

            if (student.IsUnassessed) return detail;

            var attFmt = AttendanceProgress.FormatNum(student.AttendedSessions);
            var absFmt = AttendanceProgress.FormatNum(student.AbsentSessions);

            if (student.RiskLevel == RiskLevel.HighRisk)
            {
                detail.Explanations =
                [
                    new RiskExplanation
                    {
                        FeatureName = "Điểm chuyên cần trên lớp (Có mặt 1Đ · Đi muộn -0.5Đ)",
                        ImpactScore = +0.42,
                        Description = $"Đạt {attFmt}/{student.TotalSessions} buổi ({(int)Math.Round(student.AttendanceRate * 100)}%, mất {absFmt} buổi)",
                        IsNegativeImpact = student.AbsentSessions >= 1.0
                    },
                    new RiskExplanation
                    {
                        FeatureName = "Điểm trung bình Kiểm tra & Bài tập LMS (Vắng = 0đ)",
                        ImpactScore = +0.34,
                        Description = student.HasAssignmentGrade
                            ? $"Điểm TB hiện tại: {student.AssignmentScore10:0.##}/10 · Đã làm {student.CompletedAssignments}/{student.TotalAssignments} bài (trễ {(int)Math.Round(student.LateSubmissionRate * 100)}%)"
                            : "Chưa có đợt kiểm tra/bài tập đến hạn",
                        IsNegativeImpact = student.HasAssignmentGrade && (student.AssignmentAverageScore < 60 || student.MissingAssignments > 0)
                    },
                    new RiskExplanation
                    {
                        FeatureName = "GPA trung bình các kỳ & GPA kỳ gần nhất",
                        ImpactScore = +0.26,
                        Description = $"GPA TB các kỳ: {student.GpaBefore:F2}/4.00 · GPA kỳ gần nhất: {student.LatestSemesterGpa:F2}/4.00",
                        IsNegativeImpact = student.LatestSemesterGpa < 2.30 || student.GpaBefore < 2.30
                    }
                ];

                detail.RecommendedActions =
                [
                    $"Liên hệ sớm nhắc nhở chuyên cần (đã mất {absFmt}/{student.TotalSessions} buổi; quy chế yêu cầu tối thiểu 80% thời lượng để dự thi).",
                    "Gửi thông báo cảnh báo học vụ ngay trong tuần qua Email/LMS và yêu cầu sinh viên phản hồi cam kết.",
                    "Hỗ trợ sinh viên hoàn thành bài tập LMS đúng hạn và ôn bù các bài kiểm tra điểm dưới 5 / vắng thi (0đ).",
                    "Xếp lịch trao đổi ngắn 1-1 cùng giảng viên phụ trách lớp."
                ];
            }
            else if (student.RiskLevel == RiskLevel.Moderate)
            {
                detail.Explanations =
                [
                    new RiskExplanation
                    {
                        FeatureName = "Điểm chuyên cần trên lớp",
                        ImpactScore = +0.18,
                        Description = $"Đạt {attFmt}/{student.TotalSessions} buổi ({(int)Math.Round(student.AttendanceRate * 100)}%, mất {absFmt} buổi)",
                        IsNegativeImpact = student.AbsentSessions >= 0.5
                    },
                    new RiskExplanation
                    {
                        FeatureName = "Tiến độ Kiểm tra, LMS & GPA",
                        ImpactScore = +0.20,
                        Description = $"Điểm TB: {(student.HasAssignmentGrade ? $"{student.AssignmentScore10:0.##}/10" : "chưa có")} · GPA TB: {student.GpaBefore:F2} (kỳ gần nhất: {student.LatestSemesterGpa:F2})",
                        IsNegativeImpact = true
                    }
                ];

                detail.RecommendedActions =
                [
                    "Nhắc nhở sinh viên đi học đúng giờ (đi muộn bị trừ 0.5 buổi; tổng mất >= 2/9 buổi sẽ dưới 80%).",
                    "Theo dõi sát hạn nộp bài tập LMS tuần kế tiếp để tránh phát sinh điểm 0 do quá hạn."
                ];
            }
            else
            {
                detail.Explanations =
                [
                    new RiskExplanation
                    {
                        FeatureName = "Điểm chuyên cần trên lớp",
                        ImpactScore = -0.40,
                        Description = $"Đạt {attFmt}/{student.TotalSessions} buổi ({(int)Math.Round(student.AttendanceRate * 100)}%)",
                        IsNegativeImpact = false
                    },
                    new RiskExplanation
                    {
                        FeatureName = "Tiến độ học tập & GPA tích lũy",
                        ImpactScore = -0.36,
                        Description = $"Hoàn thành {student.CompletedAssignments}/{student.TotalAssignments} bài · GPA TB: {student.GpaBefore:F2}/4.00 (kỳ gần nhất: {student.LatestSemesterGpa:F2}/4.00)",
                        IsNegativeImpact = false
                    }
                ];

                detail.RecommendedActions =
                [
                    "Sinh viên duy trì tốt chuyên cần và tiến độ học tập; tiếp tục khích lệ hoặc mời hỗ trợ nhóm Peer-Tutoring."
                ];
            }

            var progress = attendance.Read(id);
            var marks = grades.Read(id);
            var classPeers = await GetAllStudentsAsync();
            classPeers = classPeers.Where(s => string.Equals(s.ClassName, student.ClassName, StringComparison.OrdinalIgnoreCase)).ToList();
            detail.EgoGraph = EgoGraphBuilder.Build(detail, progress, marks, classPeers, includePeers: true);

            return detail;
        }

        public async Task ReEvaluateStudentRiskAsync(int id)
        {
            var student = await GetStudentByIdAsync(id);
            if (student != null)
            {
                bool wasImported;
                lock (_lock)
                {
                    wasImported = student.IsImported;
                    RefreshAcademicRecordInMemory(student);
                    if (student.IsUnassessed)
                    {
                        ApplyLiveRiskFallback(student);
                    }
                }
                await using var db = await _dbFactory.CreateDbContextAsync();
                if (wasImported && !student.IsImported)
                {
                    db.Students.Update(StudentProfileEntity.FromDomain(student));
                }
                await UpsertStudentRisksAsync(db, [student]);
                await db.SaveChangesAsync();
                interventions.UpdateOutcomeSnapshot(id, student.RiskProbability);
            }
        }

        public async Task BatchReEvaluateStudentsAsync(IEnumerable<int> studentIds)
        {
            var idSet = studentIds.Distinct().ToHashSet();
            if (idSet.Count == 0) return;

            List<Student> updated;
            var newlyUnimported = new List<Student>();
            lock (_lock)
            {
                updated = _students.Where(s => idSet.Contains(s.Id)).ToList();
                foreach (var student in updated)
                {
                    bool wasImp = student.IsImported;
                    RefreshAcademicRecordInMemory(student);
                    if (student.IsUnassessed)
                    {
                        ApplyLiveRiskFallback(student);
                    }
                    if (wasImp && !student.IsImported)
                    {
                        newlyUnimported.Add(student);
                    }
                }
            }

            if (updated.Count > 0)
            {
                await using var db = await _dbFactory.CreateDbContextAsync();
                foreach (var s in newlyUnimported)
                {
                    db.Students.Update(StudentProfileEntity.FromDomain(s));
                }
                await UpsertStudentRisksAsync(db, updated);
                await db.SaveChangesAsync();
                foreach (var s in updated)
                {
                    interventions.UpdateOutcomeSnapshot(s.Id, s.RiskProbability);
                }
            }
        }

        public async Task SyncBatchPredictionsAsync(
            IReadOnlyList<(int Id, double RiskProb, string? TopReason, double Attended, int Total)> results)
        {
            if (results.Count == 0) return;
            var changed = new List<Student>(results.Count);
            var newlyUnimported = new List<Student>();

            lock (_lock)
            {
                var byId = _students.ToDictionary(s => s.Id);
                foreach (var item in results)
                {
                    if (!byId.TryGetValue(item.Id, out var student)) continue;
                    bool wasImp = student.IsImported;
                    RefreshAcademicRecordInMemory(student);
                    if (item.Total > 0) student.TotalSessions = item.Total;
                    student.AttendedSessions = Math.Clamp(item.Attended, 0, Math.Max(1, student.TotalSessions));
                    student.HasBeenEvaluated = true;
                    student.IsImported = false;
                    student.RiskProbability = Math.Round(Math.Clamp(item.RiskProb, 0.0, 1.0), 4);
                    student.RiskLevel = ClassifyRisk(student.RiskProbability);
                    if (!string.IsNullOrWhiteSpace(item.TopReason))
                    {
                        student.TopRiskFactor = item.TopReason;
                    }
                    student.LastEvaluatedAt = DateTime.Now;
                    changed.Add(student);
                    if (wasImp)
                    {
                        newlyUnimported.Add(student);
                    }
                }
            }

            if (changed.Count > 0)
            {
                await using var db = await _dbFactory.CreateDbContextAsync();
                foreach (var s in newlyUnimported)
                {
                    db.Students.Update(StudentProfileEntity.FromDomain(s));
                }
                await UpsertStudentRisksAsync(db, changed);
                await db.SaveChangesAsync();
                foreach (var s in changed)
                {
                    interventions.UpdateOutcomeSnapshot(s.Id, s.RiskProbability);
                }
            }
        }
    }
}
