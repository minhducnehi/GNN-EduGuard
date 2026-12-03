using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using GNN_EduGuard.Data;
using GNN_EduGuard.Models;
using GNN_EduGuard.Models.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GNN_EduGuard.Services
{
    public record AppUserAccount(
        string Username,
        string Password,
        string DisplayName,
        string Email,
        string Role,
        int StudentId,
        string[] AssignedClasses);

    public static class UserAccountStore
    {
        private static readonly object Gate = new();
        private static readonly PasswordHasher<string> Hasher = new();
        private static readonly LoginAttemptLimiter LoginAttempts = new(TimeProvider.System);
        private static readonly string DummyHash = Hasher.HashPassword("unknown", AccountSecurity.UnusableRandomPassword());
        private static bool AllowDemoPasswords;
        private static IDbContextFactory<ApplicationDbContext>? DbFactory;
        private static List<AppUserAccount>? CachedAccounts;
        private static Dictionary<string, string>? CachedHashes;
        private static List<string>? CachedClasses;

        public static void Configure(IDbContextFactory<ApplicationDbContext> dbFactory, bool allowDemoPasswords = false)
        {
            lock (Gate)
            {
                DbFactory = dbFactory;
                AllowDemoPasswords = allowDemoPasswords;
                CachedAccounts = null;
                CachedHashes = null;
                CachedClasses = null;
            }
        }

        private static ApplicationDbContext CreateDb()
        {
            var factory = DbFactory ?? throw new InvalidOperationException("UserAccountStore has not been configured with ApplicationDbContext.");
            return factory.CreateDbContext();
        }

        private static void EnsureLoadedUnsafe()
        {
            if (CachedAccounts != null && CachedHashes != null && CachedClasses != null)
                return;

            using var db = CreateDb();
            CachedClasses = db.ClassRooms
                .AsNoTracking()
                .Select(c => c.ClassName)
                .OrderBy(c => c)
                .ToList();

            var mappings = db.AdvisorClasses
                .AsNoTracking()
                .ToList()
                .GroupBy(m => m.Username, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(x => x.ClassName).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray(),
                    StringComparer.OrdinalIgnoreCase);

            var studentClasses = db.Students
                .AsNoTracking()
                .Select(s => new { s.Id, s.ClassName })
                .ToDictionary(s => s.Id, s => s.ClassName);

            var rows = db.UserAccounts.AsNoTracking().OrderBy(u => u.Id).ToList();
            CachedHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            CachedAccounts = new List<AppUserAccount>(rows.Count);

            foreach (var r in rows)
            {
                CachedHashes[r.Username] = r.PasswordHash;
                string[] assigned;
                if (string.Equals(r.Role, "Advisor", StringComparison.OrdinalIgnoreCase))
                {
                    assigned = mappings.GetValueOrDefault(r.Username) ?? [];
                }
                else if (string.Equals(r.Role, "Student", StringComparison.OrdinalIgnoreCase) &&
                         r.StudentId.HasValue &&
                         studentClasses.TryGetValue(r.StudentId.Value, out var sCls) &&
                         !string.IsNullOrWhiteSpace(sCls))
                {
                    assigned = [NormalizeClassName(sCls)];
                }
                else
                {
                    assigned = [];
                }

                CachedAccounts.Add(new AppUserAccount(
                    r.Username,
                    string.Empty, // Never expose password or hash in memory DTO
                    r.DisplayName,
                    r.Email,
                    r.Role,
                    r.StudentId ?? 0,
                    assigned));
            }
        }

        public static IReadOnlyList<AppUserAccount> Accounts
        {
            get
            {
                lock (Gate)
                {
                    EnsureLoadedUnsafe();
                    return CachedAccounts!.ToList();
                }
            }
        }

        public static IReadOnlyList<AppUserAccount> GetAdvisors()
        {
            lock (Gate)
            {
                EnsureLoadedUnsafe();
                return CachedAccounts!
                    .Where(a => string.Equals(a.Role, "Advisor", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(a => a.DisplayName)
                    .ToList();
            }
        }

        public static AppUserAccount? FindByUsername(string? username)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;
            var norm = username.Trim();
            lock (Gate)
            {
                EnsureLoadedUnsafe();
                return CachedAccounts!.FirstOrDefault(a =>
                    string.Equals(a.Username, norm, StringComparison.OrdinalIgnoreCase));
            }
        }

        public static AppUserAccount? Authenticate(string? username, string? password)
        {
            if (string.IsNullOrWhiteSpace(username) || username.Length > 80 || string.IsNullOrWhiteSpace(password) || password.Length > 128)
                return null;

            var normalized = username.Trim();
            if (!LoginAttempts.TryBegin(normalized)) return null;
            AppUserAccount? account;
            string? storedHash;
            lock (Gate)
            {
                EnsureLoadedUnsafe();
                account = CachedAccounts!.FirstOrDefault(u =>
                    string.Equals(u.Username, normalized, StringComparison.OrdinalIgnoreCase));
                storedHash = account == null ? DummyHash : CachedHashes!.GetValueOrDefault(account.Username, DummyHash);
            }

            var result = VerifyPasswordForAccount(account, storedHash, password);
            if (result == PasswordVerificationResult.Failed || account == null || (!AllowDemoPasswords && password == "123456"))
                return null;

            if (result == PasswordVerificationResult.SuccessRehashNeeded)
            {
                var rehashed = Hasher.HashPassword(account.Username, password);
                lock (Gate)
                {
                    using var db = CreateDb();
                    var entity = db.UserAccounts.FirstOrDefault(u => u.Username == account.Username);
                    if (entity != null)
                    {
                        entity.PasswordHash = rehashed;
                        db.SaveChanges();
                        CachedHashes![account.Username] = rehashed;
                    }
                }
            }

            LoginAttempts.Succeeded(normalized);
            return account;
        }

        public static string CredentialVersion(string username)
        {
            lock (Gate)
            {
                EnsureLoadedUnsafe();
                return CachedHashes!.TryGetValue(username, out var hash)
                    ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash))) : string.Empty;
            }
        }

        public static bool IsCurrentPrincipal(ClaimsPrincipal? principal)
        {
            if (principal?.Identity?.IsAuthenticated != true) return false;
            var username = principal.FindFirst("Username")?.Value;
            var account = FindByUsername(username);
            return account != null && principal.IsInRole(account.Role) &&
                principal.GetStudentId() == account.StudentId &&
                (principal.FindFirst("AssignedClasses")?.Value ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(account.AssignedClasses) &&
                principal.FindFirst("CredentialVersion")?.Value == CredentialVersion(account.Username);
        }

        private static PasswordVerificationResult VerifyPasswordForAccount(AppUserAccount? account, string storedHash, string password)
        {
            var username = account?.Username ?? "unknown";
            PasswordVerificationResult result;
            try { result = Hasher.VerifyHashedPassword(username, storedHash, password); }
            catch (FormatException) { return PasswordVerificationResult.Failed; }

            if (result == PasswordVerificationResult.Failed &&
                account != null &&
                string.Equals(account.Role, "Student", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(password, account.Username, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var variant in new[] { password.ToUpperInvariant(), password.ToLowerInvariant() })
                {
                    if (variant == password) continue;
                    try
                    {
                        var fallback = Hasher.VerifyHashedPassword(username, storedHash, variant);
                        if (fallback != PasswordVerificationResult.Failed)
                            return fallback;
                    }
                    catch (FormatException) { return PasswordVerificationResult.Failed; }
                }
            }

            return result;
        }

        public static AppUserAccount ChangeOwnPassword(string? username, string? currentPassword, string? newPassword)
        {
            if (string.IsNullOrWhiteSpace(username) || username.Length > 80)
                throw new InvalidDataException("Không tìm thấy tài khoản.");
            if (string.IsNullOrWhiteSpace(currentPassword) || currentPassword.Length > 128)
                throw new InvalidDataException("Mật khẩu hiện tại không đúng.");
            if (!AccountSecurity.IsStrongPassword(newPassword))
                throw new InvalidDataException("Mật khẩu mới cần 12–128 ký tự và ít nhất 6 ký tự khác nhau.");

            var normalized = username.Trim();
            AppUserAccount? account;
            string storedHash;
            lock (Gate)
            {
                EnsureLoadedUnsafe();
                account = CachedAccounts!.FirstOrDefault(a =>
                    string.Equals(a.Username, normalized, StringComparison.OrdinalIgnoreCase));
                storedHash = account == null ? DummyHash : CachedHashes!.GetValueOrDefault(account.Username, DummyHash);
            }

            var verified = VerifyPasswordForAccount(account, storedHash, currentPassword);
            if (verified == PasswordVerificationResult.Failed || account == null || (!AllowDemoPasswords && currentPassword == "123456"))
                throw new InvalidDataException("Mật khẩu hiện tại không đúng.");

            if (string.Equals(newPassword, currentPassword, StringComparison.Ordinal) ||
                string.Equals(newPassword!.Trim(), account.Username, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Mật khẩu mới không được trùng với mật khẩu hiện tại hoặc tên đăng nhập.");

            var hash = Hasher.HashPassword(account.Username, newPassword!);
            lock (Gate)
            {
                EnsureLoadedUnsafe();
                using var db = CreateDb();
                var entity = db.UserAccounts.Single(a => a.Username == account.Username);
                entity.PasswordHash = hash;
                db.SaveChanges();
                CachedHashes![account.Username] = hash;
                LoginAttempts.Succeeded(account.Username);
                return CachedAccounts!.First(a => string.Equals(a.Username, account.Username, StringComparison.OrdinalIgnoreCase));
            }
        }

        public static void SetPassword(string username, string password)
        {
            if (!AccountSecurity.IsStrongPassword(password))
                throw new InvalidDataException("Mật khẩu cần 12–128 ký tự và ít nhất 6 ký tự khác nhau.");
            var hash = Hasher.HashPassword(username, password);
            lock (Gate)
            {
                EnsureLoadedUnsafe();
                using var db = CreateDb();
                var account = CachedAccounts!.FirstOrDefault(a => string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("Không tìm thấy tài khoản.");
                var entity = db.UserAccounts.Single(a => a.Username == account.Username);
                entity.PasswordHash = hash;
                db.SaveChanges();
                CachedHashes![account.Username] = hash;
                LoginAttempts.Succeeded(account.Username);
            }
        }

        public static string NormalizeClassName(string? raw) =>
            (raw ?? string.Empty).Trim().ToUpperInvariant();

        public static string[] GetAllClasses(IEnumerable<Student>? students = null)
        {
            lock (Gate)
            {
                EnsureLoadedUnsafe();
                var set = new HashSet<string>(CachedClasses!, StringComparer.OrdinalIgnoreCase);
                foreach (var acc in CachedAccounts!)
                {
                    foreach (var c in acc.AssignedClasses)
                    {
                        if (!string.IsNullOrWhiteSpace(c)) set.Add(c.Trim());
                    }
                }
                if (students != null)
                {
                    foreach (var s in students)
                    {
                        if (!string.IsNullOrWhiteSpace(s.ClassName)) set.Add(s.ClassName.Trim());
                    }
                }
                return set.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        public static void RegisterClasses(IEnumerable<string> classNames)
        {
            lock (Gate)
            {
                EnsureLoadedUnsafe();
                var known = new HashSet<string>(CachedClasses!, StringComparer.OrdinalIgnoreCase);
                var toInsert = new List<ClassRoomEntity>();

                foreach (var raw in classNames)
                {
                    var clean = NormalizeClassName(raw);
                    if (clean.Length > 0 && known.Add(clean))
                    {
                        toInsert.Add(new ClassRoomEntity { ClassName = clean, CreatedAt = DateTime.Now });
                        CachedClasses!.Add(clean);
                    }
                }

                if (toInsert.Count > 0)
                {
                    using var db = CreateDb();
                    db.ClassRooms.AddRange(toInsert);
                    db.SaveChanges();
                    CachedClasses!.Sort(StringComparer.OrdinalIgnoreCase);
                }
            }
        }

        public static string AddClass(string? className)
        {
            var clean = NormalizeClassName(className);
            if (clean.Length is < 2 or > 40)
                throw new InvalidDataException("Mã lớp học cần từ 2 đến 40 ký tự (ví dụ: CNTT-K24A).");

            lock (Gate)
            {
                EnsureLoadedUnsafe();
                if (!CachedClasses!.Contains(clean, StringComparer.OrdinalIgnoreCase))
                {
                    using var db = CreateDb();
                    db.ClassRooms.Add(new ClassRoomEntity { ClassName = clean, CreatedAt = DateTime.Now });
                    db.SaveChanges();
                    CachedClasses!.Add(clean);
                    CachedClasses!.Sort(StringComparer.OrdinalIgnoreCase);
                }
                return CachedClasses!.First(c => string.Equals(c, clean, StringComparison.OrdinalIgnoreCase));
            }
        }

        public static string CreateClassForAdvisor(string? className, string? username)
        {
            var clean = NormalizeClassName(className);
            if (clean.Length is < 2 or > 40)
                throw new InvalidDataException("Mã lớp học cần từ 2 đến 40 ký tự (ví dụ: CNTT-K24A).");

            lock (Gate)
            {
                EnsureLoadedUnsafe();
                var index = CachedAccounts!.FindIndex(a =>
                    string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(a.Role, "Advisor", StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    throw new InvalidDataException("Không tìm thấy tài khoản giảng viên.");

                using var db = CreateDb();
                if (CachedClasses!.Contains(clean, StringComparer.OrdinalIgnoreCase) ||
                    db.Students.Any(s => s.ClassName.ToUpper() == clean.ToUpper()))
                    throw new InvalidDataException("Lớp đã tồn tại. Hãy chọn tên lớp mới hoặc liên hệ Admin để được phân quyền lớp này.");

                var advisor = CachedAccounts[index];
                db.ClassRooms.Add(new ClassRoomEntity { ClassName = clean, CreatedAt = DateTime.Now });
                db.AdvisorClasses.Add(new AdvisorClassEntity { Username = advisor.Username, ClassName = clean });
                db.SaveChanges();

                CachedClasses!.Add(clean);
                CachedClasses.Sort(StringComparer.OrdinalIgnoreCase);
                CachedAccounts[index] = advisor with
                {
                    AssignedClasses = advisor.AssignedClasses.Append(clean)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray()
                };
                return clean;
            }
        }

        public static string DeleteEmptyClass(string? className, ClaimsPrincipal user)
        {
            var clean = NormalizeClassName(className);
            if (string.IsNullOrWhiteSpace(clean))
                throw new InvalidDataException("Vui lòng chọn lớp cần xóa.");

            lock (Gate)
            {
                EnsureLoadedUnsafe();
                var account = CachedAccounts!.FirstOrDefault(a =>
                    string.Equals(a.Username, user.FindFirst("Username")?.Value, StringComparison.OrdinalIgnoreCase));
                if (!user.IsInRole("Admin") &&
                    (!user.IsInRole("Advisor") || account?.Role != "Advisor" ||
                     !account.AssignedClasses.Contains(clean, StringComparer.OrdinalIgnoreCase)))
                    throw new UnauthorizedAccessException("Bạn chỉ được xóa lớp mình phụ trách.");

                using var strategyDb = CreateDb();
                var strategy = strategyDb.Database.CreateExecutionStrategy();
                var canonical = strategy.Execute(() =>
                {
                    using var db = CreateDb();
                    using var transaction = db.Database.BeginTransaction();
                    var classroom = db.ClassRooms.FirstOrDefault(c => c.ClassName.ToUpper() == clean.ToUpper());
                    if (classroom == null)
                        throw new InvalidDataException("Lớp học không còn tồn tại.");
                    var canonicalName = classroom.ClassName;
                    if (db.Students.Any(s => s.ClassName == canonicalName))
                        throw new InvalidDataException("Lớp đang có sinh viên nên chưa thể xóa.");
                    if (db.AttendanceSessions.Any(s => s.ClassName == canonicalName) ||
                        db.Assignments.Any(g => g.ClassName == canonicalName))
                        throw new InvalidDataException("Lớp còn dữ liệu điểm danh hoặc điểm kiểm tra nên chưa thể xóa.");

                    db.AdvisorClasses.RemoveRange(db.AdvisorClasses.Where(a => a.ClassName == canonicalName));
                    db.SaveChanges();
                    db.ClassRooms.Remove(classroom);
                    db.SaveChanges();
                    transaction.Commit();
                    return canonicalName;
                });

                CachedClasses!.RemoveAll(c => string.Equals(c, canonical, StringComparison.OrdinalIgnoreCase));
                for (var i = 0; i < CachedAccounts!.Count; i++)
                {
                    var current = CachedAccounts[i];
                    CachedAccounts[i] = current with
                    {
                        AssignedClasses = current.AssignedClasses
                            .Where(c => !string.Equals(c, canonical, StringComparison.OrdinalIgnoreCase)).ToArray()
                    };
                }
                return canonical;
            }
        }

        public static AppUserAccount CreateAdvisor(
            string? username,
            string? password,
            string? displayName,
            string? email,
            IEnumerable<string>? assignedClasses = null)
        {
            var u = (username ?? string.Empty).Trim().ToLowerInvariant();
            var p = password ?? string.Empty;
            var name = (displayName ?? string.Empty).Trim();
            var mail = (email ?? string.Empty).Trim();

            if (u.Length is < 3 or > 40 || u.Any(char.IsWhiteSpace))
                throw new InvalidDataException("Tài khoản giảng viên cần từ 3–40 ký tự và không chứa khoảng trắng.");
            if (!AccountSecurity.IsStrongPassword(p))
                throw new InvalidDataException("Mật khẩu cần 12–128 ký tự và ít nhất 6 ký tự khác nhau.");
            if (name.Length is < 2 or > 200 || mail.Length > 200)
                throw new InvalidDataException("Vui lòng nhập họ tên hiển thị của giảng viên.");

            var normalizedClasses = (assignedClasses ?? [])
                .Select(NormalizeClassName)
                .Where(c => c.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var hash = Hasher.HashPassword(u, p);

            lock (Gate)
            {
                EnsureLoadedUnsafe();
                if (CachedAccounts!.Any(a => string.Equals(a.Username, u, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"Tài khoản '{u}' đã tồn tại trong hệ thống.");

                using var db = CreateDb();
                bool addedAnyClass = false;
                foreach (var c in normalizedClasses)
                {
                    if (!CachedClasses!.Contains(c, StringComparer.OrdinalIgnoreCase))
                    {
                        db.ClassRooms.Add(new ClassRoomEntity { ClassName = c, CreatedAt = DateTime.Now });
                        CachedClasses!.Add(c);
                        addedAnyClass = true;
                    }
                }
                CachedClasses!.Sort(StringComparer.OrdinalIgnoreCase);
                if (addedAnyClass) db.SaveChanges();
                db.SaveChanges();

                var effectiveMail = mail.Length > 0 ? mail : $"{u}@edu.vn";
                db.UserAccounts.Add(new UserAccountEntity
                {
                    Username = u,
                    PasswordHash = hash,
                    DisplayName = name,
                    Email = effectiveMail,
                    Role = "Advisor",
                    StudentId = null,
                    CreatedAt = DateTime.Now
                });
                db.SaveChanges();

                if (normalizedClasses.Length > 0)
                {
                    foreach (var c in normalizedClasses)
                    {
                        db.AdvisorClasses.Add(new AdvisorClassEntity { Username = u, ClassName = c });
                    }
                    db.SaveChanges();
                }

                var created = new AppUserAccount(u, string.Empty, name, effectiveMail, "Advisor", 0, normalizedClasses);
                CachedAccounts!.Add(created);
                CachedHashes![u] = hash;
                return created;
            }
        }

        public static AppUserAccount UpdateAdvisorClasses(string? username, IEnumerable<string>? assignedClasses)
        {
            var u = (username ?? string.Empty).Trim().ToLowerInvariant();
            var normalizedClasses = (assignedClasses ?? [])
                .Select(NormalizeClassName)
                .Where(c => c.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            lock (Gate)
            {
                EnsureLoadedUnsafe();
                var idx = CachedAccounts!.FindIndex(a =>
                    string.Equals(a.Username, u, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(a.Role, "Advisor", StringComparison.OrdinalIgnoreCase));
                if (idx < 0)
                    throw new InvalidDataException("Không tìm thấy tài khoản giảng viên cần phân quyền.");

                var canonicalUser = CachedAccounts[idx].Username;
                using var db = CreateDb();

                bool addedAnyClass = false;
                foreach (var c in normalizedClasses)
                {
                    if (!CachedClasses!.Contains(c, StringComparer.OrdinalIgnoreCase))
                    {
                        db.ClassRooms.Add(new ClassRoomEntity { ClassName = c, CreatedAt = DateTime.Now });
                        CachedClasses!.Add(c);
                        addedAnyClass = true;
                    }
                }
                CachedClasses!.Sort(StringComparer.OrdinalIgnoreCase);
                if (addedAnyClass) db.SaveChanges();

                var oldMappings = db.AdvisorClasses.Where(m => m.Username == canonicalUser).ToList();
                if (oldMappings.Count > 0) db.AdvisorClasses.RemoveRange(oldMappings);

                foreach (var c in normalizedClasses)
                {
                    db.AdvisorClasses.Add(new AdvisorClassEntity { Username = canonicalUser, ClassName = c });
                }
                db.SaveChanges();

                var updated = CachedAccounts[idx] with { AssignedClasses = normalizedClasses };
                CachedAccounts[idx] = updated;
                return updated;
            }
        }

        public static void AssignAdvisorsToClass(string? className, IEnumerable<string>? advisorUsernames)
        {
            var cls = AddClass(className);
            var selected = (advisorUsernames ?? [])
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Select(u => u.Trim().ToLowerInvariant())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            lock (Gate)
            {
                EnsureLoadedUnsafe();
                using var db = CreateDb();
                var existingForClass = db.AdvisorClasses.Where(m => m.ClassName == cls).ToList();
                if (existingForClass.Count > 0) db.AdvisorClasses.RemoveRange(existingForClass);

                for (int i = 0; i < CachedAccounts!.Count; i++)
                {
                    var acc = CachedAccounts[i];
                    if (!string.Equals(acc.Role, "Advisor", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var current = acc.AssignedClasses.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (selected.Contains(acc.Username))
                    {
                        current.Add(cls);
                        db.AdvisorClasses.Add(new AdvisorClassEntity { Username = acc.Username, ClassName = cls });
                    }
                    else
                    {
                        current.Remove(cls);
                    }
                    CachedAccounts[i] = acc with { AssignedClasses = current.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray() };
                }

                db.SaveChanges();
            }
        }

        public static AppUserAccount[] GetAdvisorsForClass(string className)
        {
            lock (Gate)
            {
                EnsureLoadedUnsafe();
                return CachedAccounts!
                    .Where(a => string.Equals(a.Role, "Advisor", StringComparison.OrdinalIgnoreCase) &&
                                a.AssignedClasses.Contains(className, StringComparer.OrdinalIgnoreCase))
                    .OrderBy(a => a.DisplayName)
                    .ToArray();
            }
        }

        public static void EnsureStudentAccounts(IEnumerable<Student> students)
        {
            var list = students.Where(sv => !string.IsNullOrWhiteSpace(sv.StudentCode) && sv.Id > 0).ToList();
            if (list.Count == 0) return;

            lock (Gate)
            {
                EnsureLoadedUnsafe();
                var byUser = CachedAccounts!
                    .Select((a, idx) => (a, idx))
                    .ToDictionary(x => x.a.Username, x => x.idx, StringComparer.OrdinalIgnoreCase);

                var missing = list
                    .Where(sv => !byUser.ContainsKey(sv.StudentCode.Trim().ToLowerInvariant()))
                    .ToList();

                var newHashes = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (missing.Count > 0)
                {
                    Parallel.ForEach(missing, sv =>
                    {
                        var defaultPassword = sv.StudentCode.Trim();
                        var uname = defaultPassword.ToLowerInvariant();
                        newHashes[uname] = Hasher.HashPassword(uname, defaultPassword);
                    });
                }

                using var db = CreateDb();
                bool dbChanged = false;

                foreach (var sv in list)
                {
                    var uname = sv.StudentCode.Trim().ToLowerInvariant();
                    var email = !string.IsNullOrWhiteSpace(sv.Email) ? sv.Email.Trim() : $"{uname}@student.edu.vn";
                    var clsArr = string.IsNullOrWhiteSpace(sv.ClassName) ? Array.Empty<string>() : [NormalizeClassName(sv.ClassName)];

                    if (byUser.TryGetValue(uname, out int idx))
                    {
                        var cur = CachedAccounts![idx];
                        if (string.Equals(cur.Role, "Student", StringComparison.OrdinalIgnoreCase) &&
                            (cur.StudentId != sv.Id || cur.Email != email || cur.DisplayName != sv.FullName ||
                             !cur.AssignedClasses.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(clsArr)))
                        {
                            var dbEnt = db.UserAccounts.FirstOrDefault(u => u.Username == cur.Username);
                            if (dbEnt != null)
                            {
                                dbEnt.StudentId = sv.Id;
                                dbEnt.Email = email;
                                dbEnt.DisplayName = sv.FullName;
                                dbChanged = true;
                            }
                            CachedAccounts[idx] = cur with { StudentId = sv.Id, Email = email, DisplayName = sv.FullName, AssignedClasses = clsArr };
                        }
                    }
                    else
                    {
                        var hash = newHashes[uname];
                        db.UserAccounts.Add(new UserAccountEntity
                        {
                            Username = uname,
                            PasswordHash = hash,
                            DisplayName = sv.FullName,
                            Email = email,
                            Role = "Student",
                            StudentId = sv.Id,
                            CreatedAt = DateTime.Now
                        });
                        CachedAccounts!.Add(new AppUserAccount(uname, string.Empty, sv.FullName, email, "Student", sv.Id, clsArr));
                        CachedHashes![uname] = hash;
                        byUser[uname] = CachedAccounts.Count - 1;
                        dbChanged = true;
                    }
                }

                if (dbChanged)
                {
                    db.SaveChanges();
                }
            }
        }
    }

    public static class ClaimsPrincipalExtensions
    {
        public static void ApplyStudentScope(
            this GNN_EduGuard.Models.ViewModels.DashboardViewModel dashboardData,
            List<Student> scoped,
            InterventionStore? interventionStore = null)
        {
            dashboardData.TotalStudents = scoped.Count;
            dashboardData.HighRiskCount = scoped.Count(s => s.RiskLevel == RiskLevel.HighRisk);
            dashboardData.ModerateRiskCount = scoped.Count(s => s.RiskLevel == RiskLevel.Moderate);
            dashboardData.SafeCount = scoped.Count(s => s.RiskLevel == RiskLevel.Safe);
            if (interventionStore != null)
            {
                var cl = interventionStore.ComputeClosedLoopStats(scoped);
                dashboardData.TotalInterventionsCount = cl.TotalLogs;
                dashboardData.IntervenedStudentsCount = cl.IntervenedStudents;
                dashboardData.ImprovedAfterInterventionCount = cl.ImprovedStudents;
                dashboardData.AvgRiskReductionPercent = cl.AvgReductionPct;
            }
            dashboardData.TopHighRiskStudents = scoped
                .Where(s => s.RiskLevel == RiskLevel.HighRisk)
                .OrderByDescending(s => s.RiskProbability)
                .Take(5)
                .ToList();
            dashboardData.RecentEvaluatedStudents = scoped
                .Where(s => !s.IsUnassessed)
                .OrderByDescending(s => s.LastEvaluatedAt)
                .Take(5)
                .ToList();
        }

        public static int GetStudentId(this ClaimsPrincipal user)
        {
            var raw = user.FindFirst("StudentId")?.Value;
            return int.TryParse(raw, out var id) ? id : 0;
        }

        public static HashSet<string> GetAssignedClasses(this ClaimsPrincipal user)
        {
            var username = user.FindFirst("Username")?.Value;
            var liveAccount = UserAccountStore.FindByUsername(username);
            if (liveAccount != null)
            {
                return liveAccount.AssignedClasses.ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            // Deleted accounts never retain access through stale claims.
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        public static bool CanAccessClass(this ClaimsPrincipal user, string? className)
        {
            if (string.IsNullOrWhiteSpace(className)) return false;
            if (user.IsInRole("Admin")) return true;
            if (user.IsInRole("Advisor")) return user.GetAssignedClasses().Contains(className.Trim());
            return false;
        }

        public static bool CanAccessStudent(this ClaimsPrincipal user, Student student)
        {
            if (user.IsInRole("Admin")) return true;
            if (user.IsInRole("Advisor")) return user.GetAssignedClasses().Contains(student.ClassName);
            if (user.IsInRole("Student")) return student.Id == user.GetStudentId();
            return false;
        }

        public static List<Student> FilterByRoleScope(this ClaimsPrincipal user, IEnumerable<Student> students)
        {
            if (user.IsInRole("Admin")) return students.ToList();
            if (user.IsInRole("Advisor"))
            {
                var classes = user.GetAssignedClasses();
                return students.Where(s => classes.Contains(s.ClassName)).ToList();
            }
            if (user.IsInRole("Student"))
            {
                var studentId = user.GetStudentId();
                return students.Where(s => s.Id == studentId).ToList();
            }
            return new List<Student>();
        }
    }
}
