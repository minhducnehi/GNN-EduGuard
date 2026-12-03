using GNN_EduGuard.Models;
using GNN_EduGuard.Models.ViewModels;
using GNN_EduGuard.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GNN_EduGuard.Controllers
{
    [Authorize]
    public class StudentsController : Controller
    {
        private readonly IStudentService _studentService;
        private readonly IEmailService _emailService;
        private readonly InterventionStore _interventions;
        private string StaffRole => User.IsInRole("Admin") ? "Admin" : "Advisor";
        private readonly IConfiguration _configuration;

        public StudentsController(
            IStudentService studentService,
            IEmailService emailService,
            IConfiguration configuration,
            InterventionStore interventions)
        {
            _studentService = studentService;
            _emailService = emailService;
            _configuration = configuration;
            _interventions = interventions;
        }

        private string[] GetScopedClasses(IEnumerable<Student> allStudents)
        {
            if (User.IsInRole("Admin"))
            {
                return UserAccountStore.GetAllClasses(allStudents);
            }
            if (User.IsInRole("Advisor"))
            {
                return User.GetAssignedClasses().OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            return [];
        }

        private static List<ClassOverviewItem> BuildClassOverviews(IEnumerable<string> classNames, IEnumerable<Student> students)
        {
            var byClass = students.ToLookup(s => s.ClassName, StringComparer.OrdinalIgnoreCase);
            return classNames
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .Select(cls =>
                {
                    var list = byClass[cls].ToList();
                    return new ClassOverviewItem
                    {
                        ClassName = cls,
                        TotalStudents = list.Count,
                        HighRiskCount = list.Count(s => s.RiskLevel == RiskLevel.HighRisk),
                        ModerateRiskCount = list.Count(s => s.RiskLevel == RiskLevel.Moderate),
                        SafeCount = list.Count(s => s.RiskLevel == RiskLevel.Safe),
                        UnassessedCount = list.Count(s => s.RiskLevel == RiskLevel.Unassessed),
                        Advisors = UserAccountStore.GetAdvisorsForClass(cls)
                    };
                })
                .ToList();
        }

        // GET: /Students/Classes (Danh sách lớp học tách biệt rõ ràng từng lớp)
        [HttpGet]
        [Authorize(Roles = "Admin,Advisor")]
        public async Task<IActionResult> Classes()
        {
            var allStudents = await _studentService.GetAllStudentsAsync();
            var scopedClasses = GetScopedClasses(allStudents);
            var scopedStudents = User.FilterByRoleScope(allStudents);
            var overviews = BuildClassOverviews(scopedClasses, scopedStudents);

            ViewBag.AllAdvisors = UserAccountStore.GetAdvisors();
            return View(overviews);
        }

        [HttpPost]
        [Authorize(Roles = "Admin,Advisor")]
        [ValidateAntiForgeryToken]
        public IActionResult DeleteClass(string className)
        {
            try
            {
                var deleted = UserAccountStore.DeleteEmptyClass(className, User);
                TempData["SuccessMessage"] = $"Đã xóa lớp '{deleted}'.";
            }
            catch (UnauthorizedAccessException)
            {
                return Forbid();
            }
            catch (InvalidDataException ex)
            {
                TempData["ErrorMessage"] = ex.Message;
            }
            return RedirectToAction(nameof(Classes));
        }

        // GET: /Students/AdvisorPermissions (Trang Admin phân quyền giảng viên & quản lý lớp)
        [HttpGet]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> AdvisorPermissions()
        {
            var allStudents = await _studentService.GetAllStudentsAsync();
            var allClasses = UserAccountStore.GetAllClasses(allStudents);
            var vm = new AdvisorPermissionsViewModel
            {
                Advisors = UserAccountStore.GetAdvisors(),
                Classes = BuildClassOverviews(allClasses, allStudents)
            };
            return View(vm);
        }

        [HttpPost]
        [Authorize(Roles = "Admin,Advisor")]
        [ValidateAntiForgeryToken]
        public IActionResult CreateClass(string className, string? advisorUsername = null, string? returnTo = null)
        {
            try
            {
                var created = User.IsInRole("Admin")
                    ? UserAccountStore.AddClass(className)
                    : UserAccountStore.CreateClassForAdvisor(className, User.FindFirst("Username")?.Value);
                if (User.IsInRole("Admin") && !string.IsNullOrWhiteSpace(advisorUsername))
                {
                    var existing = UserAccountStore.GetAdvisorsForClass(created).Select(a => a.Username).Append(advisorUsername.Trim());
                    UserAccountStore.AssignAdvisorsToClass(created, existing);
                }
                TempData["SuccessMessage"] = $"Đã tạo lớp học '{created}' thành công.";
            }
            catch (InvalidDataException ex)
            {
                TempData["ErrorMessage"] = ex.Message;
            }
            return !User.IsInRole("Admin") || string.Equals(returnTo, "classes", StringComparison.OrdinalIgnoreCase)
                ? RedirectToAction(nameof(Classes))
                : RedirectToAction(nameof(AdvisorPermissions));
        }

        [HttpPost]
        [Authorize(Roles = "Admin")]
        [ValidateAntiForgeryToken]
        public IActionResult CreateAdvisor(string username, string password, string displayName, string? email, string[]? assignedClasses)
        {
            try
            {
                var created = UserAccountStore.CreateAdvisor(username, password, displayName, email, assignedClasses);
                TempData["SuccessMessage"] = $"Đã tạo tài khoản giảng viên '{created.DisplayName}' ({created.Username}) thành công.";
            }
            catch (InvalidDataException ex)
            {
                TempData["ErrorMessage"] = ex.Message;
            }
            return RedirectToAction(nameof(AdvisorPermissions));
        }

        [HttpPost]
        [Authorize(Roles = "Admin")]
        [ValidateAntiForgeryToken]
        public IActionResult UpdateAdvisorClasses(string username, string[]? assignedClasses)
        {
            try
            {
                var updated = UserAccountStore.UpdateAdvisorClasses(username, assignedClasses);
                var clsText = updated.AssignedClasses.Length > 0 ? string.Join(", ", updated.AssignedClasses) : "Chưa gán lớp";
                TempData["SuccessMessage"] = $"Đã cập nhật phân quyền lớp cho {updated.DisplayName}: {clsText}.";
            }
            catch (InvalidDataException ex)
            {
                TempData["ErrorMessage"] = ex.Message;
            }
            return RedirectToAction(nameof(AdvisorPermissions));
        }

        [HttpPost]
        [Authorize(Roles = "Admin")]
        [ValidateAntiForgeryToken]
        public IActionResult AssignClassAdvisors(string className, string[]? advisorUsernames, string? returnTo = null)
        {
            try
            {
                UserAccountStore.AssignAdvisorsToClass(className, advisorUsernames);
                var assigned = UserAccountStore.GetAdvisorsForClass(className);
                var label = assigned.Length > 0 ? string.Join(", ", assigned.Select(a => a.DisplayName)) : "Chưa phân công";
                TempData["SuccessMessage"] = $"Lớp {UserAccountStore.NormalizeClassName(className)} → Giảng viên phụ trách: {label}.";
            }
            catch (InvalidDataException ex)
            {
                TempData["ErrorMessage"] = ex.Message;
            }
            return string.Equals(returnTo, "classes", StringComparison.OrdinalIgnoreCase)
                ? RedirectToAction(nameof(Classes))
                : RedirectToAction(nameof(AdvisorPermissions));
        }

        // GET: /Students
        [Authorize(Roles = "Admin,Advisor")]
        public async Task<IActionResult> Index(string? search, RiskLevel? riskFilter, string? classFilter = null)
        {
            var allStudents = await _studentService.GetAllStudentsAsync();
            var availableClasses = GetScopedClasses(allStudents);

            if (!string.IsNullOrWhiteSpace(classFilter) && !User.CanAccessClass(classFilter))
            {
                TempData["ErrorMessage"] = $"Bạn không được phân công phụ trách lớp '{classFilter}'.";
                return RedirectToAction(nameof(Classes));
            }

            ViewBag.CurrentSearch = search;
            ViewBag.CurrentFilter = riskFilter;
            ViewBag.CurrentClass = string.IsNullOrWhiteSpace(classFilter) ? null : UserAccountStore.NormalizeClassName(classFilter);
            ViewBag.AvailableClasses = availableClasses;
            ViewBag.ClassAdvisors = !string.IsNullOrWhiteSpace(classFilter)
                ? UserAccountStore.GetAdvisorsForClass(classFilter)
                : Array.Empty<AppUserAccount>();
            ViewBag.SmtpEmail = _configuration["Smtp:Email"] ?? string.Empty;
            ViewBag.HasSmtpPassword = !string.IsNullOrWhiteSpace(_configuration["Smtp:AppPassword"]);

            var students = User.FilterByRoleScope(await _studentService.GetAllStudentsAsync(search, riskFilter));
            if (!string.IsNullOrWhiteSpace(classFilter))
            {
                students = students
                    .Where(s => string.Equals(s.ClassName, classFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            return View(students);
        }

        // GET: /Students/Roster
        [HttpGet]
        [Authorize(Roles = "Admin,Advisor")]
        public async Task<IActionResult> Roster(string? classFilter = null)
        {
            var allStudents = await _studentService.GetAllStudentsAsync();
            ViewBag.AvailableClasses = GetScopedClasses(allStudents);
            ViewBag.CurrentClass = classFilter;

            var students = User.FilterByRoleScope(allStudents);
            if (!string.IsNullOrWhiteSpace(classFilter))
            {
                students = students
                    .Where(s => string.Equals(s.ClassName, classFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            return View(students.OrderBy(s => s.ClassName).ThenBy(s => s.StudentCode).ToList());
        }

        // GET: /Students/Interventions
        [HttpGet]
        [Authorize(Roles = "Admin,Advisor")]
        public async Task<IActionResult> Interventions(string? classFilter = null)
        {
            var allStudents = await _studentService.GetAllStudentsAsync();
            var allScoped = User.FilterByRoleScope(allStudents);
            ViewBag.AvailableClasses = GetScopedClasses(allStudents);
            ViewBag.CurrentClass = classFilter;

            var filteredStudents = string.IsNullOrWhiteSpace(classFilter)
                ? allScoped
                : allScoped.Where(s => string.Equals(s.ClassName, classFilter, StringComparison.OrdinalIgnoreCase)).ToList();

            ViewBag.InterventionStatuses = _interventions.StatusByStudent();
            ViewBag.RecentLogs = filteredStudents
                .SelectMany(s => _interventions.Read(s.Id).Select(log => (Student: s, Log: log)))
                .OrderByDescending(x => x.Log.CreatedAt)
                .ToList();

            return View(filteredStudents);
        }

        // GET: /Students/Attendance
        [HttpGet]
        [Authorize(Roles = "Admin,Advisor")]
        public async Task<IActionResult> Attendance(string? classFilter = null)
        {
            var allStudents = await _studentService.GetAllStudentsAsync();
            var allScoped = User.FilterByRoleScope(allStudents);
            ViewBag.AttendanceClasses = GetScopedClasses(allStudents);
            ViewBag.CurrentClass = classFilter;

            var roster = string.IsNullOrWhiteSpace(classFilter)
                ? allScoped
                : allScoped.Where(s => string.Equals(s.ClassName, classFilter, StringComparison.OrdinalIgnoreCase)).ToList();

            return View(roster.OrderBy(s => s.ClassName).ThenBy(s => s.StudentCode).ToList());
        }

        // GET: /Students/Grades
        [HttpGet]
        [Authorize(Roles = "Admin,Advisor")]
        public async Task<IActionResult> Grades(string? classFilter = null)
        {
            var allStudents = await _studentService.GetAllStudentsAsync();
            var allScoped = User.FilterByRoleScope(allStudents);
            ViewBag.AttendanceClasses = GetScopedClasses(allStudents);
            ViewBag.CurrentClass = classFilter;

            var roster = string.IsNullOrWhiteSpace(classFilter)
                ? allScoped
                : allScoped.Where(s => string.Equals(s.ClassName, classFilter, StringComparison.OrdinalIgnoreCase)).ToList();

            return View(roster.OrderBy(s => s.ClassName).ThenBy(s => s.StudentCode).ToList());
        }

        [HttpPost]
        [Authorize(Roles = "Admin,Advisor")]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public IActionResult ImportRoster(
            IFormFile? workbook,
            string? targetClassName,
            string? returnTo,
            [FromServices] MockStudentService students)
        {
            try
            {
                var msg = students.ImportRoster(workbook, User, targetClassName);
                TempData["SuccessMessage"] = string.IsNullOrWhiteSpace(targetClassName)
                    ? msg
                    : $"Lớp {UserAccountStore.NormalizeClassName(targetClassName)}: {msg}";
            }
            catch (UnauthorizedAccessException ex)
            {
                TempData["ErrorMessage"] = ex.Message;
            }
            catch (InvalidDataException ex)
            {
                TempData["ErrorMessage"] = ex.Message;
            }

            if (string.Equals(returnTo, "home", StringComparison.OrdinalIgnoreCase))
                return RedirectToAction("Index", "Home");
            if (string.Equals(returnTo, "classes", StringComparison.OrdinalIgnoreCase))
                return RedirectToAction(nameof(Classes));
            if (string.Equals(returnTo, "class-students", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(targetClassName))
                return RedirectToAction(nameof(Index), new { classFilter = UserAccountStore.NormalizeClassName(targetClassName) });

            return RedirectToAction(nameof(Roster), new { classFilter = targetClassName });
        }

        [HttpPost]
        [Authorize(Roles = "Admin,Advisor")]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(10 * 1024 * 1024)]
        public async Task<IActionResult> ImportClassPackage(
            IFormFile? workbook,
            string? targetClassName,
            [FromServices] MockStudentService students,
            [FromServices] WeeklyAttendanceStore register,
            [FromServices] AssignmentGradeStore grades)
        {
            try
            {
                var pkg = AttendanceWorkbook.ReadFullClassPackage(workbook, targetClassName);
                var rosterMsg = students.ImportRoster(workbook, User, targetClassName);

                var allStudents = await _studentService.GetAllStudentsAsync();
                var byCode = allStudents.ToDictionary(s => s.StudentCode, StringComparer.OrdinalIgnoreCase);
                var affectedIds = pkg.Students
                    .Where(r => byCode.ContainsKey(r.StudentCode))
                    .Select(r => byCode[r.StudentCode].Id)
                    .Distinct()
                    .ToList();

                int importedSessions = 0;
                foreach (var attBatch in pkg.AttendanceBatches)
                {
                    var classStudents = pkg.Students
                        .Where(r => byCode.ContainsKey(r.StudentCode))
                        .Select(r => byCode[r.StudentCode])
                        .GroupBy(s => s.ClassName, StringComparer.OrdinalIgnoreCase);

                    foreach (var clsGrp in classStudents)
                    {
                        var credits = clsGrp.ToDictionary(
                            sv => sv.Id,
                            sv => attBatch.StudentCredits.TryGetValue(sv.StudentCode, out var c) ? c : 0.0);
                        try
                        {
                            register.Import(clsGrp.Key, attBatch.Session, attBatch.Session, clsGrp.Select(s => s.Id).ToArray(), credits);
                            importedSessions++;
                        }
                        catch (InvalidDataException)
                        {
                            // Skip already-imported session idempotently
                        }
                    }
                }

                int importedGradeBatches = 0;
                foreach (var grBatch in pkg.GradeBatches)
                {
                    var matchedClasses = grBatch.StudentGrades.Keys
                        .Where(byCode.ContainsKey)
                        .Select(code => byCode[code].ClassName)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    foreach (var clsName in matchedClasses)
                    {
                        var clsRoster = allStudents
                            .Where(s => string.Equals(s.ClassName, clsName, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        var fullEntries = clsRoster.ToDictionary(
                            sv => sv.Id,
                            sv => grBatch.StudentGrades.TryGetValue(sv.StudentCode, out var item)
                                ? item
                                : new GradeImportItem(0m, Submitted: false, IsLate: false));
                        grades.ImportDetailed(clsName, grBatch.Session, grBatch.Session, grBatch.AssignmentName, fullEntries);
                        importedGradeBatches++;
                    }
                }

                if (affectedIds.Count > 0 && (importedSessions > 0 || importedGradeBatches > 0))
                {
                    await _studentService.BatchReEvaluateStudentsAsync(affectedIds);
                }

                var primaryClass = pkg.Students.Select(s => UserAccountStore.NormalizeClassName(s.ClassName)).FirstOrDefault();
                TempData["SuccessMessage"] =
                    $"Nhập trọn gói thành công ({string.Join(", ", pkg.DetectedSheets)}): {rosterMsg} · " +
                    $"Điểm danh: {importedSessions} buổi · Đầu điểm KT/BT: {importedGradeBatches} đợt · Đã chạy suy luận GNN Batch cho {affectedIds.Count} SV!";

                return !string.IsNullOrWhiteSpace(primaryClass)
                    ? RedirectToAction(nameof(Index), new { classFilter = primaryClass })
                    : RedirectToAction(nameof(Roster));
            }
            catch (UnauthorizedAccessException ex)
            {
                TempData["ErrorMessage"] = ex.Message;
            }
            catch (InvalidDataException ex)
            {
                TempData["ErrorMessage"] = ex.Message;
            }
            return RedirectToAction(nameof(Roster), new { classFilter = targetClassName });
        }

        // GET: /Students/ExportExcel
        [Authorize(Roles = "Admin,Advisor")]
        public async Task<IActionResult> ExportExcel(
            string? search,
            RiskLevel? riskFilter,
            string? classFilter,
            [FromServices] WeeklyAttendanceStore register,
            [FromServices] AssignmentGradeStore grades)
        {
            var scopedStudents = User.FilterByRoleScope(await _studentService.GetAllStudentsAsync(search, riskFilter));
            if (!string.IsNullOrWhiteSpace(classFilter))
            {
                scopedStudents = scopedStudents
                    .Where(s => string.Equals(s.ClassName, classFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            var workbook = StudentReportWorkbook.Create(scopedStudents, register, grades, _interventions.StatusByStudent());
            var suffix = string.IsNullOrWhiteSpace(classFilter) ? "TheoLop" : UserAccountStore.NormalizeClassName(classFilter);
            var fileName = $"BaoCao_CanhBaoHocVu_{suffix}_GNN_{DateTime.Now:yyyyMMdd_HHmm}.xlsx";
            return File(workbook, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        // POST: /Students/SendBulkWarningEmails
        [HttpPost]
        [Authorize(Roles = "Admin,Advisor")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendBulkWarningEmails(
            string? search,
            RiskLevel? riskFilter,
            string? classFilter,
            string? advisorNote)
        {
            var advisor = User.Identity?.Name;
            if (string.IsNullOrWhiteSpace(advisor)) return Forbid();
            var students = User.FilterByRoleScope(await _studentService.GetAllStudentsAsync(search, riskFilter))
                .Where(s => s.RiskLevel is RiskLevel.HighRisk or RiskLevel.Moderate)
                .ToList();
            if (!string.IsNullOrWhiteSpace(classFilter))
            {
                students = students
                    .Where(s => string.Equals(s.ClassName, classFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            if (!students.Any())
            {
                TempData["ErrorMessage"] = "Không có sinh viên nào trong danh sách hiện tại để gửi email cảnh báo.";
                return RedirectToAction(nameof(Index), new { search, riskFilter, classFilter });
            }

            var result = await _emailService.SendBulkWarningEmailsAsync(students, advisorNote);

            foreach (var student in students.Where(s => result.SentStudentIds.Contains(s.Id)))
                _interventions.Add(new InterventionLog
                {
                    StudentId = student.Id,
                    AdvisorRole = StaffRole,
                    AdvisorName = advisor,
                    ActionType = "Gửi Email & Nhắc nhở LMS",
                    WarningBaseline = student.RiskProbability,
                    FollowUpLevel = student.FollowUpLevel,
                    WarningContent = result.SentWarningContent[student.Id],
                    DueDate = DateOnly.FromDateTime(DateTime.Now.AddDays(7)),
                    AdvisorNotes = string.IsNullOrWhiteSpace(advisorNote)
                        ? "Đã gửi cảnh báo học vụ qua email."
                        : $"Đã gửi cảnh báo học vụ qua email. Lời nhắn cố vấn: {advisorNote.Trim()}"
                });

            if (result.SentCount > 0 && result.FailedCount == 0)
            {
                TempData["SuccessMessage"] = $"Đã gửi Gmail cảnh báo thành công tới {result.SentCount}/{result.TotalTargets} sinh viên!";
            }
            else if (result.SentCount > 0 && result.FailedCount > 0)
            {
                var firstErr = result.Errors.FirstOrDefault() ?? string.Empty;
                TempData["ErrorMessage"] = $"Đã gửi {result.SentCount}/{result.TotalTargets} email, thất bại {result.FailedCount}. Chi tiết: {firstErr}";
            }
            else
            {
                var firstErr = result.Errors.FirstOrDefault() ?? "Không thể gửi email qua Gmail SMTP.";
                TempData["ErrorMessage"] = $"Gửi Gmail thất bại ({result.FailedCount}/{result.TotalTargets}): {firstErr}";
            }

            return RedirectToAction(nameof(Index), new { search, riskFilter, classFilter });
        }

        private async Task<bool> CanManageStudentAsync(int studentId)
        {
            var student = await _studentService.GetStudentByIdAsync(studentId);
            return student != null && User.CanAccessStudent(student);
        }

        // GET: /Students/Details/1
        public async Task<IActionResult> Details(int id)
        {
            if (User.IsInRole("Student"))
            {
                var allowedId = User.GetStudentId();
                if (id != allowedId)
                {
                    TempData["ErrorMessage"] = "Vì lý do bảo mật quyền riêng tư, sinh viên chỉ được xem lộ trình học tập cá nhân của chính mình.";
                    return RedirectToAction(nameof(Details), new { id = allowedId });
                }
            }

            var student = await _studentService.GetStudentByIdAsync(id);
            if (student == null) return NotFound();
            if (!User.CanAccessStudent(student)) return Forbid();
            var detail = await _studentService.GetStudentRiskDetailAsync(id);
            if (detail == null) return NotFound();

            if (User.IsInRole("Student") && detail.EgoGraph != null)
            {
                var peerIds = detail.EgoGraph.Nodes
                    .Where(n => n.NodeType == "peer")
                    .Select(n => n.Id)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (peerIds.Count > 0)
                {
                    detail.EgoGraph.Nodes.RemoveAll(n => peerIds.Contains(n.Id));
                    detail.EgoGraph.Edges.RemoveAll(e => peerIds.Contains(e.Source) || peerIds.Contains(e.Target));
                    detail.EgoGraph.Summary.TotalNodes = detail.EgoGraph.Nodes.Count;
                    detail.EgoGraph.Summary.TotalEdges = detail.EgoGraph.Edges.Count;
                    detail.EgoGraph.Summary.IncludesPeers = false;
                }
            }

            return View(detail);
        }

        // POST: /Students/ReEvaluate/1
        [HttpPost]
        [Authorize(Roles = "Admin,Advisor")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReEvaluate(int id)
        {
            if (!await CanManageStudentAsync(id))
            {
                TempData["ErrorMessage"] = "Bạn không có quyền thao tác trên sinh viên thuộc lớp khác.";
                return RedirectToAction(nameof(Index));
            }

            await _studentService.ReEvaluateStudentRiskAsync(id);
            var student = await _studentService.GetStudentByIdAsync(id);
            TempData["SuccessMessage"] = $"Đã cập nhật đánh giá nguy cơ học tập cho {student!.FullName}.";
            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [Authorize(Roles = "Admin,Advisor")]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public async Task<IActionResult> ImportAttendance(string className, int sessionNumber, IFormFile? workbook,
            [FromServices] WeeklyAttendanceStore register)
        {
            var roster = User.FilterByRoleScope(await _studentService.GetAllStudentsAsync())
                .Where(s => string.Equals(s.ClassName, className, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (roster.Length == 0)
            {
                TempData["ErrorMessage"] = $"Lớp {className} hiện chưa có sinh viên trong danh sách. Hãy tải danh sách sinh viên lên lớp trước.";
                return RedirectToAction(nameof(Attendance), new { classFilter = className });
            }
            try
            {
                if (sessionNumber is < 1 or > 9)
                    throw new InvalidDataException("Chọn buổi học từ 1 đến 9.");
                if (workbook == null || workbook.Length is < 1 or > 5242880 ||
                    !string.Equals(Path.GetExtension(workbook.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Chọn tệp Excel .xlsx có dung lượng tối đa 5 MB.");
                using var stream = workbook.OpenReadStream();
                var rows = AttendanceWorkbook.ReadCredits(stream);
                var known = roster.ToDictionary(s => s.StudentCode, StringComparer.OrdinalIgnoreCase);
                var unknown = rows.Keys.Where(code => !known.ContainsKey(code)).ToArray();
                if (unknown.Length > 0)
                    throw new InvalidDataException($"Có {unknown.Length} mã ngoài danh sách lớp: {string.Join(", ", unknown.Take(5))}. Chưa ghi điểm danh.");

                var creditsById = roster.ToDictionary(
                    s => s.Id,
                    s => rows.TryGetValue(s.StudentCode, out var c) ? c : 0.0);
                register.Import(roster[0].ClassName, sessionNumber, sessionNumber, roster.Select(s => s.Id).ToArray(), creditsById);

                await _studentService.BatchReEvaluateStudentsAsync(roster.Select(s => s.Id));

                int fullPresent = creditsById.Values.Count(c => c >= 0.99);
                int lateCount = creditsById.Values.Count(c => Math.Abs(c - 0.5) < 0.01);
                int absentCount = roster.Length - fullPresent - lateCount;
                int highNow = roster.Count(s => s.RiskLevel == RiskLevel.HighRisk);
                int modNow = roster.Count(s => s.RiskLevel == RiskLevel.Moderate);
                var lateNote = lateCount > 0 ? $", {lateCount} đi muộn (-0.5Đ)" : "";
                var alertNote = (highNow + modNow) > 0
                    ? $" · Cảnh báo AI tức thời: {highNow} Nguy cơ cao, {modNow} Nguy cơ vừa."
                    : " · Tất cả sinh viên đang trong ngưỡng an toàn.";
                TempData["SuccessMessage"] = $"Buổi {sessionNumber} · {roster[0].ClassName}: {fullPresent} có mặt (1Đ){lateNote}, {absentCount} vắng{alertNote}";
            }
            catch (InvalidDataException ex) { TempData["ErrorMessage"] = ex.Message; }
            catch (System.Xml.XmlException) { TempData["ErrorMessage"] = "Tệp Excel không đọc được. Hãy lưu lại dưới dạng .xlsx."; }
            return RedirectToAction(nameof(Attendance), new { classFilter = className });
        }

        [HttpPost]
        [Authorize(Roles = "Admin,Advisor")]
        [ValidateAntiForgeryToken]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public async Task<IActionResult> ImportGrades(string className, int sessionNumber, string assignment,
            IFormFile? workbook, [FromServices] AssignmentGradeStore grades)
        {
            var roster = User.FilterByRoleScope(await _studentService.GetAllStudentsAsync())
                .Where(s => string.Equals(s.ClassName, className, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(s => s.StudentCode, StringComparer.OrdinalIgnoreCase);
            if (roster.Count == 0)
            {
                TempData["ErrorMessage"] = $"Lớp {className} hiện chưa có sinh viên trong danh sách. Hãy tải danh sách sinh viên lên lớp trước.";
                return RedirectToAction(nameof(Grades), new { classFilter = className });
            }
            try
            {
                if (sessionNumber is < 1 or > 9 || string.IsNullOrWhiteSpace(assignment) || assignment.Length > 120)
                    throw new InvalidDataException("Chọn buổi học từ 1 đến 9 và nhập tên bài tập (tối đa 120 ký tự).");
                if (workbook == null || workbook.Length is < 1 or > 5242880 ||
                    !string.Equals(Path.GetExtension(workbook.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Chọn file Excel .xlsx tối đa 5 MB.");
                using var stream = workbook.OpenReadStream();
                var rows = AttendanceWorkbook.ReadGradeDetails(stream, sessionNumber, assignment.Trim());
                var unknown = rows.Keys.Where(code => !roster.ContainsKey(code)).ToArray();
                if (unknown.Length > 0)
                    throw new InvalidDataException($"Có mã ngoài lớp: {string.Join(", ", unknown.Take(5))}. Chưa cập nhật điểm.");

                // Mọi sinh viên trong lớp nhưng không có dòng trong file bài kiểm tra/bài tập của buổi đó cũng được ghi nhận 0đ (chưa nộp/vắng)
                var fullEntries = roster.Values.ToDictionary(
                    sv => sv.Id,
                    sv => rows.TryGetValue(sv.StudentCode, out var item) ? item : new GradeImportItem(0m, Submitted: false, IsLate: false));

                grades.ImportDetailed(roster.Values.First().ClassName, sessionNumber, sessionNumber, assignment.Trim(), fullEntries);
                await _studentService.BatchReEvaluateStudentsAsync(roster.Values.Select(s => s.Id));

                int missedZero = fullEntries.Values.Count(x => !x.Submitted);
                int lowCount = fullEntries.Values.Count(x => x.Score < 5m);
                int highNow = roster.Values.Count(s => s.RiskLevel == RiskLevel.HighRisk);
                int modNow = roster.Values.Count(s => s.RiskLevel == RiskLevel.Moderate);
                TempData["SuccessMessage"] =
                    $"Buổi {sessionNumber} · Đã cập nhật {fullEntries.Count} điểm cho '{assignment.Trim()}' " +
                    $"(vắng/chưa nộp tính 0đ: {missedZero} SV · điểm < 5: {lowCount} SV) · Cảnh báo AI tức thời: {highNow} Nguy cơ cao, {modNow} Nguy cơ vừa.";
            }
            catch (InvalidDataException ex) { TempData["ErrorMessage"] = ex.Message; }
            catch (System.Xml.XmlException) { TempData["ErrorMessage"] = "Không đọc được file Excel."; }
            return RedirectToAction(nameof(Grades), new { classFilter = className });
        }

        // POST: /Students/AddIntervention
        [HttpPost]
        [Authorize(Roles = "Admin,Advisor")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddIntervention(int studentId, string actionType, string notes, DateOnly? dueDate)
        {
            if (!await CanManageStudentAsync(studentId))
            {
                TempData["ErrorMessage"] = "Bạn không có quyền ghi nhật ký cho sinh viên thuộc lớp khác.";
                return RedirectToAction(nameof(Index));
            }

            if (!ModelState.IsValid || string.IsNullOrWhiteSpace(actionType) || string.IsNullOrWhiteSpace(notes))
            {
                TempData["ErrorMessage"] = "Vui lòng nhập nội dung ghi chú can thiệp học vụ.";
                return RedirectToAction(nameof(Details), new { id = studentId });
            }

            if (dueDate.HasValue && dueDate.Value <= DateOnly.FromDateTime(DateTime.Today))
            {
                TempData["ErrorMessage"] = "Hạn phản hồi phải sau ngày tạo nhật ký.";
                return RedirectToAction(nameof(Details), new { id = studentId });
            }

            var advisorName = User.Identity?.Name;
            if (string.IsNullOrWhiteSpace(advisorName)) return Forbid();
            var targetStudent = await _studentService.GetStudentByIdAsync(studentId);
            var baseRisk = targetStudent != null && !targetStudent.IsUnassessed ? (double?)targetStudent.RiskProbability : null;
            _interventions.Add(new InterventionLog
            {
                StudentId = studentId,
                AdvisorRole = StaffRole,
                AdvisorName = advisorName,
                ActionType = actionType.Trim(),
                AdvisorNotes = notes.Trim(),
                DueDate = dueDate,
                WarningBaseline = baseRisk,
                RiskAfter = baseRisk,
                RiskDelta = baseRisk.HasValue ? 0.0 : null
            });
            TempData["SuccessMessage"] = "Đã lưu nhật ký can thiệp học vụ vào hồ sơ theo dõi sinh viên!";
            return RedirectToAction(nameof(Details), new { id = studentId });
        }

        [HttpPost, Authorize(Roles = "Student"), ValidateAntiForgeryToken]
        public IActionResult SubmitCommitment(int logId, string commitment)
        {
            var log = _interventions.Find(logId);
            if (log == null) return NotFound();
            if (log.StudentId != User.GetStudentId()) return Forbid();
            if (string.IsNullOrWhiteSpace(commitment)) return BadRequest("Cần nhập nội dung cam kết.");
            if (!_interventions.Respond(logId, log.StudentId, commitment)) return Conflict("Phiếu đã hoàn tất.");
            return RedirectToAction(nameof(Details), new { id = log.StudentId });
        }

        [HttpPost, Authorize(Roles = "Admin,Advisor"), ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateInterventionStatus(int logId, string status)
        {
            var log = _interventions.Find(logId);
            if (log == null) return NotFound();
            if (!await CanManageStudentAsync(log.StudentId)) return Forbid();
            if (status != nameof(InterventionStatus.Completed)) return BadRequest();
            if (!_interventions.Complete(logId, log.StudentId)) return Conflict("Chỉ hoàn tất phiếu đã có cam kết.");
            return RedirectToAction(nameof(Details), new { id = log.StudentId });
        }
    }
}
