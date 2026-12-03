using System.Collections.Concurrent;
using System.Text.Json;
using GNN_EduGuard.Models;
using GNN_EduGuard.Models.Entities;
using GNN_EduGuard.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace GNN_EduGuard.Data;

public sealed class SchemaModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        (context.GetType(), ApplicationDbContext.ActiveSchema, designTime);
}

#pragma warning disable EF1002 // Schema identifier is strictly regex-validated (^[a-z0-9_]+$) above
public static class DatabaseInitializer
{
    private static readonly PasswordHasher<string> Hasher = new();

    private record LegacySessionJson(
        string Term,
        string ClassName,
        int Week,
        int Number,
        int[] Roster,
        int[] Present,
        Dictionary<int, double>? Credits = null);

    public static string BuildSchemaDdl(string schema) => $@"
CREATE TABLE IF NOT EXISTS ""{schema}"".classes (
    id SERIAL PRIMARY KEY,
    class_name VARCHAR(40) NOT NULL UNIQUE,
    created_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW()
);
COMMENT ON TABLE ""{schema}"".classes IS 'Danh mục lớp học (ví dụ: CNTT-K23A, CNTT-K23B)';

CREATE TABLE IF NOT EXISTS ""{schema}"".students (
    id INTEGER PRIMARY KEY,
    student_code VARCHAR(50) NOT NULL UNIQUE,
    full_name VARCHAR(200) NOT NULL,
    email VARCHAR(200) NOT NULL DEFAULT '',
    class_name VARCHAR(40) NOT NULL REFERENCES ""{schema}"".classes(class_name) ON UPDATE CASCADE ON DELETE RESTRICT,
    gender VARCHAR(20) NOT NULL DEFAULT '',
    age INTEGER NOT NULL DEFAULT 0,
    gpa_cumulative DOUBLE PRECISION NOT NULL DEFAULT 0,
    gpa_latest DOUBLE PRECISION NOT NULL DEFAULT 0,
    has_previous_gpa BOOLEAN NOT NULL DEFAULT TRUE,
    has_latest_gpa BOOLEAN NOT NULL DEFAULT TRUE,
    is_imported BOOLEAN NOT NULL DEFAULT TRUE
);
CREATE INDEX IF NOT EXISTS ix_students_class_name ON ""{schema}"".students(class_name);
COMMENT ON TABLE ""{schema}"".students IS 'Hồ sơ gốc của sinh viên và nền tảng GPA đầu vào';

CREATE TABLE IF NOT EXISTS ""{schema}"".student_risks (
    student_id INTEGER PRIMARY KEY REFERENCES ""{schema}"".students(id) ON DELETE CASCADE,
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
CREATE INDEX IF NOT EXISTS ix_student_risks_level ON ""{schema}"".student_risks(model_risk_level, risk_probability DESC);
COMMENT ON TABLE ""{schema}"".student_risks IS 'Kết quả dự báo nguy cơ học vụ AI (GNN) và chỉ số học tập tổng hợp của từng sinh viên';

CREATE TABLE IF NOT EXISTS ""{schema}"".users (
    id SERIAL PRIMARY KEY,
    username VARCHAR(80) NOT NULL UNIQUE,
    password_hash VARCHAR(512) NOT NULL,
    display_name VARCHAR(200) NOT NULL,
    email VARCHAR(200) NOT NULL DEFAULT '',
    role VARCHAR(30) NOT NULL CHECK (role IN ('Admin', 'Advisor', 'Student')),
    student_id INTEGER NULL UNIQUE REFERENCES ""{schema}"".students(id) ON DELETE CASCADE,
    created_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW()
);
COMMENT ON TABLE ""{schema}"".users IS 'Tài khoản đăng nhập và phân quyền hệ thống (Admin, Advisor, Student)';

CREATE TABLE IF NOT EXISTS ""{schema}"".class_advisors (
    username VARCHAR(80) NOT NULL REFERENCES ""{schema}"".users(username) ON UPDATE CASCADE ON DELETE CASCADE,
    class_name VARCHAR(40) NOT NULL REFERENCES ""{schema}"".classes(class_name) ON UPDATE CASCADE ON DELETE CASCADE,
    PRIMARY KEY (username, class_name)
);
CREATE INDEX IF NOT EXISTS ix_class_advisors_class_name ON ""{schema}"".class_advisors(class_name);
COMMENT ON TABLE ""{schema}"".class_advisors IS 'Phân công giảng viên / cố vấn học tập phụ trách từng lớp';

CREATE TABLE IF NOT EXISTS ""{schema}"".class_sessions (
    id SERIAL PRIMARY KEY,
    term VARCHAR(40) NOT NULL DEFAULT 'current',
    class_name VARCHAR(40) NOT NULL REFERENCES ""{schema}"".classes(class_name) ON UPDATE CASCADE ON DELETE CASCADE,
    week INTEGER NOT NULL,
    session_number INTEGER NOT NULL,
    created_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW(),
    UNIQUE (term, class_name, week, session_number)
);
COMMENT ON TABLE ""{schema}"".class_sessions IS 'Danh mục các buổi học tổ chức điểm danh của từng lớp';

CREATE TABLE IF NOT EXISTS ""{schema}"".attendance (
    id SERIAL PRIMARY KEY,
    session_id INTEGER NOT NULL REFERENCES ""{schema}"".class_sessions(id) ON DELETE CASCADE,
    student_id INTEGER NOT NULL REFERENCES ""{schema}"".students(id) ON DELETE CASCADE,
    credit DOUBLE PRECISION NOT NULL CHECK (credit >= 0 AND credit <= 1),
    is_late BOOLEAN NOT NULL DEFAULT FALSE,
    UNIQUE (session_id, student_id)
);
CREATE INDEX IF NOT EXISTS ix_attendance_student_id ON ""{schema}"".attendance(student_id);
COMMENT ON TABLE ""{schema}"".attendance IS 'Điểm chuyên cần chi tiết của sinh viên theo buổi học (1.0: có mặt, 0.5: đi muộn, 0.0: vắng)';

CREATE TABLE IF NOT EXISTS ""{schema}"".assignments (
    id SERIAL PRIMARY KEY,
    term VARCHAR(40) NOT NULL DEFAULT 'current',
    class_name VARCHAR(40) NOT NULL REFERENCES ""{schema}"".classes(class_name) ON UPDATE CASCADE ON DELETE CASCADE,
    week INTEGER NOT NULL,
    session_number INTEGER NOT NULL,
    title VARCHAR(150) NOT NULL,
    created_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW(),
    UNIQUE (term, class_name, week, session_number, title)
);
COMMENT ON TABLE ""{schema}"".assignments IS 'Danh mục đầu bài tập LMS và bài kiểm tra định kỳ của từng lớp';

CREATE TABLE IF NOT EXISTS ""{schema}"".grades (
    id SERIAL PRIMARY KEY,
    assignment_id INTEGER NOT NULL REFERENCES ""{schema}"".assignments(id) ON DELETE CASCADE,
    student_id INTEGER NOT NULL REFERENCES ""{schema}"".students(id) ON DELETE CASCADE,
    score NUMERIC(5,2) NOT NULL CHECK (score >= 0 AND score <= 10),
    submitted BOOLEAN NOT NULL DEFAULT TRUE,
    is_late BOOLEAN NOT NULL DEFAULT FALSE,
    updated_at TIMESTAMP WITHOUT TIME ZONE NOT NULL DEFAULT NOW(),
    UNIQUE (assignment_id, student_id)
);
CREATE INDEX IF NOT EXISTS ix_grades_student_id ON ""{schema}"".grades(student_id);
COMMENT ON TABLE ""{schema}"".grades IS 'Điểm số, trạng thái nộp bài và trễ hạn của từng sinh viên';

CREATE TABLE IF NOT EXISTS ""{schema}"".interventions (
    id SERIAL PRIMARY KEY,
    student_id INTEGER NOT NULL REFERENCES ""{schema}"".students(id) ON DELETE CASCADE,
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
CREATE INDEX IF NOT EXISTS ix_interventions_student_id ON ""{schema}"".interventions(student_id);
COMMENT ON TABLE ""{schema}"".interventions IS 'Nhật ký cảnh báo sớm qua Email, cam kết sinh viên và theo dõi sau can thiệp';

ALTER TABLE ""{schema}"".classes ENABLE ROW LEVEL SECURITY;
ALTER TABLE ""{schema}"".students ENABLE ROW LEVEL SECURITY;
ALTER TABLE ""{schema}"".student_risks ENABLE ROW LEVEL SECURITY;
ALTER TABLE ""{schema}"".users ENABLE ROW LEVEL SECURITY;
ALTER TABLE ""{schema}"".class_advisors ENABLE ROW LEVEL SECURITY;
ALTER TABLE ""{schema}"".class_sessions ENABLE ROW LEVEL SECURITY;
ALTER TABLE ""{schema}"".attendance ENABLE ROW LEVEL SECURITY;
ALTER TABLE ""{schema}"".assignments ENABLE ROW LEVEL SECURITY;
ALTER TABLE ""{schema}"".grades ENABLE ROW LEVEL SECURITY;
ALTER TABLE ""{schema}"".interventions ENABLE ROW LEVEL SECURITY;
";

    public static async Task InitializeAsync(
        IDbContextFactory<ApplicationDbContext> dbFactory,
        string contentRootPath,
        bool isE2eTest,
        ILogger logger,
        bool allowDemoAccounts = false,
        IConfiguration? configuration = null)
    {
        var schema = ApplicationDbContext.ActiveSchema;
        if (!System.Text.RegularExpressions.Regex.IsMatch(schema, @"^[a-z0-9_]+$"))
            throw new InvalidOperationException($"Invalid schema name: {schema}");

        await using var db = await dbFactory.CreateDbContextAsync();

        if (isE2eTest)
        {
            await db.Database.ExecuteSqlRawAsync($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;");
            await db.Database.ExecuteSqlRawAsync($"CREATE SCHEMA \"{schema}\";");
        }
        else
        {
            // Tự động dọn schema test tạm nếu lần chạy kiểm thử trước bị ngắt đột ngột
            await db.Database.ExecuteSqlRawAsync("DROP SCHEMA IF EXISTS \"eduguard_e2e_test\" CASCADE;");
        }

        await db.Database.ExecuteSqlRawAsync(BuildSchemaDdl(schema));

        if (isE2eTest)
        {
            if (!await db.UserAccounts.AnyAsync())
            {
                await SeedDefaultBaselineOnlyAsync(db);
                logger.LogInformation("[Supabase] Initialized isolated E2E test schema '{Schema}' on PostgreSQL.", schema);
            }
            return;
        }

        if (!allowDemoAccounts)
            await EnsureProductionAdminAsync(db, configuration);

        var appData = Path.Combine(contentRootPath, "App_Data");
        bool hasAllTablesSeeded =
            await db.ClassRooms.AnyAsync() &&
            await db.UserAccounts.AnyAsync() &&
            (!File.Exists(Path.Combine(appData, "student-roster.json")) || await db.Students.AnyAsync()) &&
            (!File.Exists(Path.Combine(appData, "attendance-sessions.json")) || await db.AttendanceSessions.AnyAsync()) &&
            (!File.Exists(Path.Combine(appData, "assignment-grades.json")) || await db.Grades.AnyAsync()) &&
            (!File.Exists(Path.Combine(appData, "interventions.json")) || await db.InterventionLogs.AnyAsync());

        if (hasAllTablesSeeded)
        {
            logger.LogInformation(
                "[Supabase] Connected to '{Schema}' (3NF): {Classes} classes, {Students} students, {Users} users, {Sessions} class_sessions, {Assignments} assignments ({Grades} grades), {Interventions} interventions.",
                schema,
                await db.ClassRooms.CountAsync(),
                await db.Students.CountAsync(),
                await db.UserAccounts.CountAsync(),
                await db.AttendanceSessions.CountAsync(),
                await db.Assignments.CountAsync(),
                await db.Grades.CountAsync(),
                await db.InterventionLogs.CountAsync());
            return;
        }

        await SeedFromLegacyJsonOrDefaultsAsync(db, appData, schema, logger, allowDemoAccounts);
    }

    private static async Task EnsureProductionAdminAsync(ApplicationDbContext db, IConfiguration? configuration)
    {
        var admins = await db.UserAccounts.Where(u => u.Role == "Admin").ToListAsync();
        bool IsDemo(UserAccountEntity account)
        {
            try { return Hasher.VerifyHashedPassword(account.Username, account.PasswordHash, "123456") != PasswordVerificationResult.Failed; }
            catch (FormatException) { return true; }
        }
        var weakAdmins = admins.Where(IsDemo).ToList();
        if (admins.Count > 0 && weakAdmins.Count == 0) return;
        var bootstrap = configuration?["Security:BootstrapAdminPassword"];
        if (!AccountSecurity.IsStrongPassword(bootstrap))
            throw new InvalidOperationException("Production requires Security__BootstrapAdminPassword (12-128 characters, at least 6 distinct characters) to create an administrator or replace demo credentials. Set it through a secret, never source control.");
        if (admins.Count == 0)
        {
            db.UserAccounts.Add(new UserAccountEntity
            {
                Username = "admin", PasswordHash = Hasher.HashPassword("admin", bootstrap!),
                DisplayName = "Quản trị hệ thống", Email = "", Role = "Admin", CreatedAt = DateTime.Now
            });
        }
        else
        {
            // Only the named bootstrap admin receives the supplied secret. Other weak
            // administrators are disabled until an administrator provisions a unique password.
            var bootstrapAdmin = weakAdmins.FirstOrDefault(u => u.Username == "admin") ?? weakAdmins[0];
            foreach (var account in weakAdmins)
                account.PasswordHash = Hasher.HashPassword(account.Username,
                    account == bootstrapAdmin ? bootstrap! : AccountSecurity.UnusableRandomPassword());
        }
        await db.SaveChangesAsync();
    }

    public static async Task DropTestSchemaAsync(IDbContextFactory<ApplicationDbContext> dbFactory)
    {
        var schema = ApplicationDbContext.ActiveSchema;
        if (schema != "eduguard_e2e_test") return;
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.ExecuteSqlRawAsync($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE;");
    }

    private static async Task SeedDefaultBaselineOnlyAsync(ApplicationDbContext db)
    {
        var defaultClasses = new[] { "CNTT-K23A", "CNTT-K23B", "CNTT-K23C" };
        foreach (var cls in defaultClasses)
        {
            db.ClassRooms.Add(new ClassRoomEntity { ClassName = cls, CreatedAt = DateTime.Now });
        }
        await db.SaveChangesAsync();

        var defaults = new (string User, string Pass, string Name, string Mail, string Role, string[] Classes)[]
        {
            ("admin", "123456", "PĐT. Quản trị Học vụ", "daotao@edu.vn", "Admin", []),
            ("gv.cntta", "123456", "GV. Nguyễn Minh Đức", "duc.nguyen@edu.vn", "Advisor", ["CNTT-K23A", "CNTT-K23B"]),
            ("gv.cnttc", "123456", "GV. Lê Thị Hương", "huong.le@edu.vn", "Advisor", ["CNTT-K23C"])
        };

        foreach (var d in defaults)
        {
            db.UserAccounts.Add(new UserAccountEntity
            {
                Username = d.User,
                PasswordHash = Hasher.HashPassword(d.User, d.Pass),
                DisplayName = d.Name,
                Email = d.Mail,
                Role = d.Role,
                StudentId = null,
                CreatedAt = DateTime.Now
            });
        }
        await db.SaveChangesAsync();

        foreach (var d in defaults)
        {
            foreach (var cls in d.Classes)
            {
                db.AdvisorClasses.Add(new AdvisorClassEntity { Username = d.User, ClassName = cls });
            }
        }
        await db.SaveChangesAsync();
    }

    private static async Task SeedFromLegacyJsonOrDefaultsAsync(
        ApplicationDbContext db,
        string appData,
        string schema,
        ILogger logger,
        bool allowDemoAccounts)
    {
        var classesSet = new HashSet<string>(["CNTT-K23A", "CNTT-K23B", "CNTT-K23C"], StringComparer.OrdinalIgnoreCase);

        var classesFile = Path.Combine(appData, "classes.json");
        if (File.Exists(classesFile))
        {
            var rawClasses = JsonSerializer.Deserialize<List<string>>(await File.ReadAllTextAsync(classesFile)) ?? [];
            foreach (var c in rawClasses)
            {
                var clean = UserAccountStore.NormalizeClassName(c);
                if (clean.Length > 0) classesSet.Add(clean);
            }
        }

        var rosterFile = Path.Combine(appData, "student-roster.json");
        var rosterEntries = File.Exists(rosterFile)
            ? JsonSerializer.Deserialize<List<RosterEntry>>(await File.ReadAllTextAsync(rosterFile)) ?? []
            : [];

        foreach (var r in rosterEntries)
        {
            var clean = UserAccountStore.NormalizeClassName(r.ClassName);
            if (clean.Length > 0) classesSet.Add(clean);
        }

        var accountsFile = Path.Combine(appData, "user-accounts.json");
        var rawAccounts = File.Exists(accountsFile)
            ? JsonSerializer.Deserialize<List<AppUserAccount>>(await File.ReadAllTextAsync(accountsFile)) ?? []
            : [
                new("admin", "123456", "PĐT. Quản trị Học vụ", "daotao@edu.vn", "Admin", 0, []),
                new("gv.cntta", "123456", "GV. Nguyễn Minh Đức", "duc.nguyen@edu.vn", "Advisor", 0, ["CNTT-K23A", "CNTT-K23B"]),
                new("gv.cnttc", "123456", "GV. Lê Thị Hương", "huong.le@edu.vn", "Advisor", 0, ["CNTT-K23C"])
            ];

        foreach (var acc in rawAccounts)
        {
            foreach (var c in acc.AssignedClasses ?? [])
            {
                var clean = UserAccountStore.NormalizeClassName(c);
                if (clean.Length > 0) classesSet.Add(clean);
            }
        }

        // 1. Insert Classes
        var existingClasses = (await db.ClassRooms.Select(c => c.ClassName).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var cls in classesSet.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if (!existingClasses.Contains(cls))
            {
                db.ClassRooms.Add(new ClassRoomEntity { ClassName = cls, CreatedAt = DateTime.Now });
            }
        }
        await db.SaveChangesAsync();

        // 2. Insert Students & StudentRisks (1-1 split)
        var existingStudentIds = (await db.Students.Select(s => s.Id).ToListAsync()).ToHashSet();
        var domainStudents = rosterEntries
            .Select(r =>
            {
                var s = r.ToStudent();
                s.ClassName = UserAccountStore.NormalizeClassName(s.ClassName);
                return s;
            })
            .ToList();
        var validStudentIds = domainStudents.Select(s => s.Id).Concat(existingStudentIds).ToHashSet();
        var missingStudents = domainStudents.Where(s => !existingStudentIds.Contains(s.Id)).ToList();
        if (missingStudents.Count > 0)
        {
            db.Students.AddRange(missingStudents.Select(StudentProfileEntity.FromDomain));
            db.StudentRisks.AddRange(missingStudents.Select(StudentRiskEntity.FromDomain));
            await db.SaveChangesAsync();
        }

        // 3. Insert Missing Users + Class Advisors
        var existingUsers = (await db.UserAccounts.Select(u => u.Username).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var accountsToInsert = rawAccounts
            .Where(a => !existingUsers.Contains(a.Username.Trim().ToLowerInvariant()))
            .ToList();

        if (accountsToInsert.Count > 0)
        {
            var hashedByUser = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Parallel.ForEach(accountsToInsert, acc =>
            {
                var u = acc.Username.Trim().ToLowerInvariant();
                var isStudent = string.Equals(acc.Role, "Student", StringComparison.OrdinalIgnoreCase);
                var rawPass = isStudent
                    ? u.ToUpperInvariant()
                    : allowDemoAccounts
                        ? (string.IsNullOrEmpty(acc.Password) ? "123456" : acc.Password)
                        : (AccountSecurity.IsStrongPassword(acc.Password) ? acc.Password : AccountSecurity.UnusableRandomPassword());
                hashedByUser[u] = Hasher.HashPassword(u, rawPass);
            });

            var seenUsers = new HashSet<string>(existingUsers, StringComparer.OrdinalIgnoreCase);
            var seenStudentIds = (await db.UserAccounts.Where(u => u.StudentId != null).Select(u => u.StudentId!.Value).ToListAsync()).ToHashSet();
            var advisorMappingsToAdd = new List<AdvisorClassEntity>();
            foreach (var acc in accountsToInsert)
            {
                var u = acc.Username.Trim().ToLowerInvariant();
                if (!seenUsers.Add(u)) continue;
                int? sid = acc.StudentId > 0 && validStudentIds.Contains(acc.StudentId) && seenStudentIds.Add(acc.StudentId)
                    ? acc.StudentId
                    : null;
                db.UserAccounts.Add(new UserAccountEntity
                {
                    Username = u,
                    PasswordHash = hashedByUser[u],
                    DisplayName = acc.DisplayName,
                    Email = acc.Email,
                    Role = acc.Role,
                    StudentId = sid,
                    CreatedAt = DateTime.Now
                });

                if (string.Equals(acc.Role, "Advisor", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var cls in (acc.AssignedClasses ?? []).Select(UserAccountStore.NormalizeClassName).Where(c => c.Length > 0).Distinct())
                    {
                        advisorMappingsToAdd.Add(new AdvisorClassEntity { Username = u, ClassName = cls });
                    }
                }
            }
            await db.SaveChangesAsync();

            if (advisorMappingsToAdd.Count > 0)
            {
                db.AdvisorClasses.AddRange(advisorMappingsToAdd);
                await db.SaveChangesAsync();
            }
        }

        // 4. Insert Class Sessions & Attendance
        var sessionsFile = Path.Combine(appData, "attendance-sessions.json");
        if (File.Exists(sessionsFile) && !await db.AttendanceSessions.AnyAsync())
        {
            var rawSessions = JsonSerializer.Deserialize<List<LegacySessionJson>>(await File.ReadAllTextAsync(sessionsFile)) ?? [];
            foreach (var rs in rawSessions)
            {
                var cls = UserAccountStore.NormalizeClassName(rs.ClassName);
                if (!classesSet.Contains(cls)) continue;
                var sessionEntity = new AttendanceSessionEntity
                {
                    Term = string.IsNullOrWhiteSpace(rs.Term) ? "current" : rs.Term,
                    ClassName = cls,
                    Week = rs.Week,
                    SessionNumber = rs.Number,
                    CreatedAt = DateTime.Now
                };
                var presentSet = (rs.Present ?? []).ToHashSet();
                foreach (var sid in (rs.Roster ?? []).Distinct())
                {
                    if (!validStudentIds.Contains(sid)) continue;
                    double credit = rs.Credits != null && rs.Credits.TryGetValue(sid, out var cVal)
                        ? Math.Clamp(Math.Round(cVal, 2), 0.0, 1.0)
                        : (presentSet.Contains(sid) ? 1.0 : 0.0);
                    sessionEntity.Records.Add(new AttendanceRecordEntity
                    {
                        StudentId = sid,
                        Credit = credit,
                        IsLate = Math.Abs(credit - 0.5) < 0.01
                    });
                }
                db.AttendanceSessions.Add(sessionEntity);
            }
            await db.SaveChangesAsync();
        }

        // 5. Insert Normalized Assignments & Student Grades
        var gradesFile = Path.Combine(appData, "assignment-grades.json");
        if (File.Exists(gradesFile) && !await db.Grades.AnyAsync())
        {
            var rawGrades = JsonSerializer.Deserialize<List<AssignmentMark>>(await File.ReadAllTextAsync(gradesFile)) ?? [];
            var assignmentsByKey = new Dictionary<(string, string, int, int, string), AssignmentEntity>();
            var seenGradeKeys = new HashSet<(string, string, int, int, string, int)>();

            foreach (var g in rawGrades)
            {
                if (!validStudentIds.Contains(g.StudentId)) continue;
                var cls = UserAccountStore.NormalizeClassName(g.ClassName);
                if (!classesSet.Contains(cls)) continue;
                var term = string.IsNullOrWhiteSpace(g.Term) ? "current" : g.Term;
                var aName = g.Assignment.Trim();
                var aKey = (term.ToLowerInvariant(), cls.ToLowerInvariant(), g.Week, g.Session, aName.ToLowerInvariant());
                var rowKey = (aKey.Item1, aKey.Item2, g.Week, g.Session, aKey.Item5, g.StudentId);
                if (!seenGradeKeys.Add(rowKey)) continue;

                if (!assignmentsByKey.TryGetValue(aKey, out var assignmentEnt))
                {
                    assignmentEnt = new AssignmentEntity
                    {
                        Term = term,
                        ClassName = cls,
                        Week = g.Week,
                        SessionNumber = g.Session,
                        Title = aName,
                        CreatedAt = DateTime.Now
                    };
                    assignmentsByKey[aKey] = assignmentEnt;
                    db.Assignments.Add(assignmentEnt);
                }

                assignmentEnt.Grades.Add(new StudentGradeEntity
                {
                    StudentId = g.StudentId,
                    Score = Math.Clamp(g.Score, 0m, 10m),
                    Submitted = g.Submitted,
                    IsLate = g.IsLate,
                    UpdatedAt = DateTime.Now
                });
            }
            await db.SaveChangesAsync();
        }

        // 6. Insert Interventions & sync sequence
        var interventionsFile = Path.Combine(appData, "interventions.json");
        if (File.Exists(interventionsFile) && !await db.InterventionLogs.AnyAsync())
        {
            var rawInterventions = JsonSerializer.Deserialize<List<InterventionLog>>(await File.ReadAllTextAsync(interventionsFile)) ?? [];
            foreach (var log in rawInterventions)
            {
                if (!validStudentIds.Contains(log.StudentId)) continue;
                db.InterventionLogs.Add(log);
            }
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync(
                $"SELECT setval(pg_get_serial_sequence('\"{schema}\".interventions', 'id'), COALESCE((SELECT MAX(id) FROM \"{schema}\".interventions), 1), true);");
        }

        logger.LogInformation(
            "[Supabase] Initialized 3NF schema '{Schema}': {Classes} classes, {Students} students, {Users} users, {Sessions} class_sessions, {Assignments} assignments ({Grades} grades), {Interventions} interventions.",
            schema,
            await db.ClassRooms.CountAsync(),
            await db.Students.CountAsync(),
            await db.UserAccounts.CountAsync(),
            await db.AttendanceSessions.CountAsync(),
            await db.Assignments.CountAsync(),
            await db.Grades.CountAsync(),
            await db.InterventionLogs.CountAsync());
    }
}
