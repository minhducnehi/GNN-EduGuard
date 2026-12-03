using System.Security.Claims;
using GNN_EduGuard.Models;
using GNN_EduGuard.Services;
using GNN_EduGuard.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GNN_EduGuard.Controllers.Api
{
    public record PortalLoginRequest(string Username, string Password);
    public record PortalWarningReplyRequest(string Code, string Commitment);
    public record PortalBulkEmailRequest(string? Search, RiskLevel? RiskFilter, string? AdvisorNote, string? ClassFilter = null);
    public record PortalAddInterventionRequest(string ActionType, string Notes, DateOnly? DueDate);
    public record PortalCommitmentRequest(string Commitment);
    public record PortalCreateClassRequest(string ClassName, string? AdvisorUsername = null);
    public record PortalCreateAdvisorRequest(string Username, string Password, string DisplayName, string? Email, string[]? AssignedClasses);
    public record PortalAssignClassesRequest(string[]? AssignedClasses);
    public record PortalAssignAdvisorsRequest(string[]? AdvisorUsernames);

    [ApiController]
    [Route("api/portal")]
    public class PortalApiController : ControllerBase
    {
        private readonly IStudentService _studentService;
        private readonly IEmailService _emailService;
        private readonly InterventionStore _interventions;
        private readonly WeeklyAttendanceStore _attendance;
        private readonly AssignmentGradeStore _grades;
        private readonly IConfiguration _configuration;

        public PortalApiController(
            IStudentService studentService,
            IEmailService emailService,
            InterventionStore interventions,
            WeeklyAttendanceStore attendance,
            AssignmentGradeStore grades,
            IConfiguration configuration)
        {
            _studentService = studentService;
            _emailService = emailService;
            _interventions = interventions;
            _attendance = attendance;
            _grades = grades;
            _configuration = configuration;
        }

        private string StaffRole => User.IsInRole("Admin") ? "Admin" : "Advisor";

        private object BuildCurrentUserPayload()
        {
            var isAuth = User.Identity?.IsAuthenticated == true;
            if (!isAuth)
            {
                return new { isAuthenticated = false };
            }

            var role = User.IsInRole("Admin") ? "Admin" : (User.IsInRole("Student") ? "Student" : "Advisor");
            var assignedClasses = User.GetAssignedClasses().OrderBy(x => x).ToArray();
            return new
            {
                isAuthenticated = true,
                username = User.FindFirst("Username")?.Value ?? string.Empty,
                displayName = User.Identity?.Name ?? string.Empty,
                email = User.FindFirst(ClaimTypes.Email)?.Value ?? string.Empty,
                role,
                roleLabel = role switch
                {
                    "Admin" => "Quản trị viên (Admin)",
                    "Student" => "Sinh viên",
                    _ => "Giáo viên / Cố vấn"
                },
                studentId = User.GetStudentId(),
                assignedClasses
            };
        }

        [AllowAnonymous]
        [HttpGet("csrf")]
        public IActionResult GetCsrfToken([FromServices] Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery)
        {
            Response.Headers.CacheControl = "no-store";
            return Ok(new { token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken });
        }

        [AllowAnonymous]
        [HttpGet("me")]
        public IActionResult GetMe() => Ok(BuildCurrentUserPayload());

        [AllowAnonymous]
        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] PortalLoginRequest req)
        {
            var account = UserAccountStore.Authenticate(req.Username, req.Password);
            if (account == null)
            {
                return Unauthorized(new { message = "Tên đăng nhập hoặc mật khẩu không đúng. Vui lòng kiểm tra lại." });
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.Name, account.DisplayName),
                new(ClaimTypes.Email, account.Email),
                new(ClaimTypes.Role, account.Role),
                new("Username", account.Username),
                new("CredentialVersion", UserAccountStore.CredentialVersion(account.Username)),
                new("StudentId", account.StudentId.ToString()),
                new("AssignedClasses", string.Join(",", account.AssignedClasses))
            };

            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var principal = new ClaimsPrincipal(identity);

            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                principal,
                new AuthenticationProperties { IsPersistent = true });

            return Ok(new
            {
                isAuthenticated = true,
                username = account.Username,
                displayName = account.DisplayName,
                email = account.Email,
                role = account.Role,
                roleLabel = account.Role switch
                {
                    "Admin" => "Quản trị viên (Admin)",
                    "Student" => "Sinh viên",
                    _ => "Giáo viên / Cố vấn"
                },
                studentId = account.StudentId,
                assignedClasses = account.AssignedClasses
            });
        }

        [AllowAnonymous]
        [HttpPost("logout")]
        public async Task<IActionResult> Logout()
        {
            HttpContext.RequestServices.GetRequiredService<WaitingRoomService>()
                .Release(Request.Cookies[WaitingRoomMiddleware.CookieName]);
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Ok(new { ok = true });
        }

        [AllowAnonymous]
        [HttpPost("warning-reply")]
        public IActionResult WarningReply([FromBody] PortalWarningReplyRequest req)
        {
            if (string.IsNullOrWhiteSpace(req.Code) || req.Code.Trim().Length != 32 ||
                string.IsNullOrWhiteSpace(req.Commitment) || req.Commitment.Length > 2000 ||
                !_interventions.RespondByCode(req.Code, req.Commitment))
            {
                return BadRequest(new
                {
                    message = "Kiểm tra mã trong email mới nhất (32 ký tự) và nhập cam kết tối đa 2.000 ký tự. Mã chỉ dùng được một lần."
                });
            }

            return Ok(new { message = "EduGuard đã ghi nhận cam kết của bạn thành công." });
        }

        [Authorize(Roles = "Admin,Advisor")]
        [HttpGet("dashboard")]
        public async Task<IActionResult> GetDashboard()
        {
            var data = await _studentService.GetDashboardDataAsync();
            if (User.IsInRole("Advisor"))
            {
                data.ApplyStudentScope(User.FilterByRoleScope(await _studentService.GetAllStudentsAsync()), _interventions);
            }
            return Ok(data);
        }

        [Authorize(Roles = "Admin,Advisor")]
        [HttpGet("classes")]
        public async Task<IActionResult> GetClasses()
        {
            var allStudents = await _studentService.GetAllStudentsAsync();
            var scopedClasses = User.IsInRole("Admin")
                ? UserAccountStore.GetAllClasses(allStudents)
                : User.GetAssignedClasses().OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray();
            var scopedStudents = User.FilterByRoleScope(allStudents);
            var byClass = scopedStudents.ToLookup(s => s.ClassName, StringComparer.OrdinalIgnoreCase);

            var items = scopedClasses.Select(cls =>
            {
                var list = byClass[cls].ToList();
                var advisors = UserAccountStore.GetAdvisorsForClass(cls);
                return new
                {
                    className = cls,
                    totalStudents = list.Count,
                    highRiskCount = list.Count(s => s.RiskLevel == RiskLevel.HighRisk),
                    moderateRiskCount = list.Count(s => s.RiskLevel == RiskLevel.Moderate),
                    safeCount = list.Count(s => s.RiskLevel == RiskLevel.Safe),
                    unassessedCount = list.Count(s => s.RiskLevel == RiskLevel.Unassessed),
                    advisors = advisors.Select(a => new { a.Username, a.DisplayName, a.Email })
                };
            }).ToArray();

            return Ok(new { items });
        }

        [Authorize(Roles = "Admin")]
        [HttpGet("admin/advisors")]
        public async Task<IActionResult> GetAdvisorsAdmin()
        {
            var allClasses = UserAccountStore.GetAllClasses(await _studentService.GetAllStudentsAsync());
            var advisors = UserAccountStore.GetAdvisors().Select(a => new
            {
                username = a.Username,
                displayName = a.DisplayName,
                email = a.Email,
                assignedClasses = a.AssignedClasses
            });
            return Ok(new { advisors, classes = allClasses });
        }

        [Authorize(Roles = "Admin")]
        [HttpPost("admin/classes")]
        public IActionResult CreateClassAdmin([FromBody] PortalCreateClassRequest req)
        {
            try
            {
                var created = UserAccountStore.AddClass(req.ClassName);
                if (!string.IsNullOrWhiteSpace(req.AdvisorUsername))
                {
                    var existing = UserAccountStore.GetAdvisorsForClass(created).Select(a => a.Username).Append(req.AdvisorUsername.Trim());
                    UserAccountStore.AssignAdvisorsToClass(created, existing);
                }
                return Ok(new { className = created, message = $"Đã tạo lớp học '{created}' thành công." });
            }
            catch (InvalidDataException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        [Authorize(Roles = "Admin")]
        [HttpPost("admin/advisors")]
        public IActionResult CreateAdvisorAdmin([FromBody] PortalCreateAdvisorRequest req)
        {
            try
            {
                var created = UserAccountStore.CreateAdvisor(req.Username, req.Password, req.DisplayName, req.Email, req.AssignedClasses);
                return Ok(new
                {
                    message = $"Đã tạo tài khoản giảng viên '{created.DisplayName}' thành công.",
                    advisor = new { created.Username, created.DisplayName, created.Email, created.AssignedClasses }
                });
            }
            catch (InvalidDataException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        [Authorize(Roles = "Admin")]
        [HttpPost("admin/advisors/{username}/classes")]
        public IActionResult UpdateAdvisorClassesAdmin(string username, [FromBody] PortalAssignClassesRequest req)
        {
            try
            {
                var updated = UserAccountStore.UpdateAdvisorClasses(username, req.AssignedClasses);
                return Ok(new
                {
                    message = $"Đã cập nhật phân quyền lớp cho {updated.DisplayName}.",
                    advisor = new { updated.Username, updated.DisplayName, updated.Email, updated.AssignedClasses }
                });
            }
            catch (InvalidDataException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        [Authorize(Roles = "Admin")]
        [HttpPost("admin/classes/{className}/advisors")]
        public IActionResult AssignClassAdvisorsAdmin(string className, [FromBody] PortalAssignAdvisorsRequest req)
        {
            try
            {
                UserAccountStore.AssignAdvisorsToClass(className, req.AdvisorUsernames);
                var assigned = UserAccountStore.GetAdvisorsForClass(className);
                return Ok(new
                {
                    message = $"Đã cập nhật giảng viên phụ trách lớp {UserAccountStore.NormalizeClassName(className)}.",
                    advisors = assigned.Select(a => new { a.Username, a.DisplayName, a.Email })
                });
            }
            catch (InvalidDataException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        [Authorize(Roles = "Admin,Advisor")]
        [HttpGet("students")]
        public async Task<IActionResult> GetStudents(
            [FromQuery] string? search,
            [FromQuery] RiskLevel? riskFilter,
            [FromQuery] string? classFilter = null)
        {
            if (!string.IsNullOrWhiteSpace(classFilter) && !User.CanAccessClass(classFilter))
            {
                return Forbid();
            }

            var allStudents = await _studentService.GetAllStudentsAsync();
            var attendanceClasses = User.IsInRole("Admin")
                ? UserAccountStore.GetAllClasses(allStudents)
                : User.GetAssignedClasses().OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray();
            var filtered = User.FilterByRoleScope(await _studentService.GetAllStudentsAsync(search, riskFilter));
            if (!string.IsNullOrWhiteSpace(classFilter))
            {
                filtered = filtered
                    .Where(s => string.Equals(s.ClassName, classFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            var statusLookup = _interventions.StatusByStudent();

            var enrichedStudents = filtered.Select(s =>
            {
                var weekly = _attendance.Read(s.Id);
                var marks = _grades.Read(s.Id);
                var completion = _grades.ReadCompletion(s.Id, s.ClassName, s.CompletedAssignments, s.TotalAssignments);
                var exactAvg = _grades.ExactAverage(s.Id);
                return new
                {
                    student = s,
                    weeklySummary = weekly.Summary,
                    weeklyWarnings = weekly.Warnings,
                    heldSessions = weekly.Held,
                    presentSessions = weekly.Present,
                    absentSessions = weekly.Absent,
                    lateSessions = weekly.LateCount,
                    completedAssignments = completion.Completed,
                    totalAssignments = completion.Total,
                    computedAssignmentGrade = _grades.RoundedAverage(s.Id, s.AssignmentGrade),
                    exactAssignmentAverage = exactAvg,
                    lowMarks = marks.Where(m => m.IsLow).Select(m => new
                    {
                        m.Session,
                        m.Assignment,
                        m.Score,
                        m.Submitted,
                        m.IsLate
                    })
                };
            }).ToList();

            var classSummary = filtered.GroupBy(s => s.ClassName).OrderBy(g => g.Key).Select(g =>
                {
                    var counts = g.SelectMany(s => statusLookup[s.Id]).ToLookup(st => st);
                    return new
                    {
                        className = g.Key,
                        pending = counts[InterventionStatus.PendingResponse].Count(),
                        committed = counts[InterventionStatus.Committed].Count(),
                        completed = counts[InterventionStatus.Completed].Count()
                    };
                }).ToArray();

            var smtpEmail = _configuration["Smtp:Email"] ?? string.Empty;
            var hasSmtpPassword = !string.IsNullOrWhiteSpace(_configuration["Smtp:AppPassword"]);

            return Ok(new
            {
                items = enrichedStudents,
                attendanceClasses,
                smtp = new
                {
                    email = smtpEmail,
                    ready = !string.IsNullOrWhiteSpace(smtpEmail) && hasSmtpPassword
                },
                classInterventionSummary = classSummary
            });
        }

        [Authorize(Roles = "Admin,Advisor")]
        [HttpPost("students/bulk-email")]
        public async Task<IActionResult> SendBulkEmail([FromBody] PortalBulkEmailRequest req)
        {
            var advisor = User.Identity?.Name;
            if (string.IsNullOrWhiteSpace(advisor)) return Forbid();

            var targets = User.FilterByRoleScope(await _studentService.GetAllStudentsAsync(req.Search, req.RiskFilter))
                .Where(s => s.RiskLevel is RiskLevel.HighRisk or RiskLevel.Moderate)
                .ToList();
            if (!string.IsNullOrWhiteSpace(req.ClassFilter))
            {
                targets = targets
                    .Where(s => string.Equals(s.ClassName, req.ClassFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }

            if (targets.Count == 0)
            {
                return BadRequest(new { message = "Không có sinh viên nhóm cần lưu ý hoặc nguy cơ cao trong danh sách hiện tại." });
            }

            var result = await _emailService.SendBulkWarningEmailsAsync(targets, req.AdvisorNote);
            foreach (var student in targets.Where(s => result.SentStudentIds.Contains(s.Id)))
            {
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
                    AdvisorNotes = string.IsNullOrWhiteSpace(req.AdvisorNote)
                        ? "Đã gửi cảnh báo học vụ qua email."
                        : $"Đã gửi cảnh báo học vụ qua email. Lời nhắn cố vấn: {req.AdvisorNote.Trim()}"
                });
            }

            if (result.SentCount > 0 && result.FailedCount == 0)
            {
                return Ok(new { message = $"Đã gửi Gmail cảnh báo thành công tới {result.SentCount}/{result.TotalTargets} sinh viên!", result });
            }

            var err = result.Errors.FirstOrDefault() ?? "Không thể gửi email qua Gmail SMTP.";
            return StatusCode(result.SentCount > 0 ? 200 : 400, new
            {
                message = result.SentCount > 0
                    ? $"Đã gửi {result.SentCount}/{result.TotalTargets} email, thất bại {result.FailedCount}: {err}"
                    : $"Gửi Gmail thất bại ({result.FailedCount}/{result.TotalTargets}): {err}",
                result
            });
        }

        [Authorize(Roles = "Admin,Advisor")]
        [HttpGet("students/roster-template")]
        public IActionResult RosterTemplate([FromServices] IWebHostEnvironment environment) =>
            PhysicalFile(Path.Combine(environment.WebRootPath, "templates", "danh-sach-sinh-vien.xlsx"),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "Danh-sach-sinh-vien.xlsx");

        [Authorize(Roles = "Admin,Advisor")]
        [HttpPost("students/import-roster")]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public IActionResult ImportRoster(
            [FromForm] IFormFile? workbook,
            [FromForm] string? targetClassName,
            [FromServices] MockStudentService students)
        {
            try { return Ok(new { message = students.ImportRoster(workbook, User, targetClassName) }); }
            catch (UnauthorizedAccessException ex) { return StatusCode(403, new { message = ex.Message }); }
            catch (InvalidDataException ex) { return BadRequest(new { message = ex.Message }); }
        }

        [Authorize(Roles = "Admin,Advisor")]
        [HttpPost("students/import-attendance")]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public async Task<IActionResult> ImportAttendance([FromForm] string className, [FromForm] int sessionNumber, [FromForm] IFormFile? workbook)
        {
            var roster = User.FilterByRoleScope(await _studentService.GetAllStudentsAsync())
                .Where(s => string.Equals(s.ClassName, className, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (roster.Length == 0) return Forbid();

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
                _attendance.Import(roster[0].ClassName, sessionNumber, sessionNumber, roster.Select(s => s.Id).ToArray(), creditsById);
                await _studentService.BatchReEvaluateStudentsAsync(roster.Select(s => s.Id));

                int fullPresent = creditsById.Values.Count(c => c >= 0.99);
                int lateCount = creditsById.Values.Count(c => Math.Abs(c - 0.5) < 0.01);
                int absentCount = roster.Length - fullPresent - lateCount;
                int highNow = roster.Count(s => s.RiskLevel == RiskLevel.HighRisk);
                int modNow = roster.Count(s => s.RiskLevel == RiskLevel.Moderate);
                var lateNote = lateCount > 0 ? $", {lateCount} đi muộn (-0.5Đ)" : "";

                return Ok(new
                {
                    message = $"Buổi {sessionNumber} · {roster[0].ClassName}: {fullPresent} có mặt{lateNote}, {absentCount} vắng · Cảnh báo AI: {highNow} Nguy cơ cao, {modNow} Nguy cơ vừa.",
                    highRiskCount = highNow,
                    moderateRiskCount = modNow,
                    safeCount = roster.Count(s => s.RiskLevel == RiskLevel.Safe)
                });
            }
            catch (InvalidDataException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
            catch (System.Xml.XmlException)
            {
                return BadRequest(new { message = "Tệp Excel không đọc được. Hãy lưu lại dưới dạng .xlsx." });
            }
        }

        [Authorize(Roles = "Admin,Advisor")]
        [HttpPost("students/import-grades")]
        [RequestSizeLimit(6 * 1024 * 1024)]
        public async Task<IActionResult> ImportGrades([FromForm] string className, [FromForm] int sessionNumber, [FromForm] string assignment, [FromForm] IFormFile? workbook)
        {
            var roster = User.FilterByRoleScope(await _studentService.GetAllStudentsAsync())
                .Where(s => string.Equals(s.ClassName, className, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(s => s.StudentCode, StringComparer.OrdinalIgnoreCase);
            if (roster.Count == 0) return Forbid();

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

                var fullEntries = roster.Values.ToDictionary(
                    sv => sv.Id,
                    sv => rows.TryGetValue(sv.StudentCode, out var item) ? item : new GradeImportItem(0m, Submitted: false, IsLate: false));

                _grades.ImportDetailed(roster.Values.First().ClassName, sessionNumber, sessionNumber, assignment.Trim(), fullEntries);
                await _studentService.BatchReEvaluateStudentsAsync(roster.Values.Select(s => s.Id));

                int missedZero = fullEntries.Values.Count(x => !x.Submitted);
                int lowCount = fullEntries.Values.Count(x => x.Score < 5m);
                int highNow = roster.Values.Count(s => s.RiskLevel == RiskLevel.HighRisk);
                int modNow = roster.Values.Count(s => s.RiskLevel == RiskLevel.Moderate);

                return Ok(new
                {
                    message = $"Buổi {sessionNumber} · Đã cập nhật {fullEntries.Count} điểm cho bài {assignment.Trim()} (vắng/chưa nộp tính 0đ: {missedZero}, điểm < 5: {lowCount}) · Cảnh báo AI: {highNow} Nguy cơ cao, {modNow} Nguy cơ vừa.",
                    missedCount = missedZero,
                    lowScoreCount = lowCount,
                    highRiskCount = highNow,
                    moderateRiskCount = modNow
                });
            }
            catch (InvalidDataException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
            catch (System.Xml.XmlException)
            {
                return BadRequest(new { message = "Không đọc được file Excel." });
            }
        }

        [Authorize]
        [HttpGet("students/{id:int}")]
        public async Task<IActionResult> GetStudentDetail(int id)
        {
            if (User.IsInRole("Student"))
            {
                var allowedId = User.GetStudentId();
                if (id != allowedId)
                {
                    return StatusCode(403, new { message = "Sinh viên chỉ được xem lộ trình học tập cá nhân của chính mình.", allowedStudentId = allowedId });
                }
            }

            var student = await _studentService.GetStudentByIdAsync(id);
            if (student == null) return NotFound(new { message = "Không tìm thấy sinh viên." });
            if (!User.CanAccessStudent(student)) return Forbid();

            var detail = await _studentService.GetStudentRiskDetailAsync(id);
            if (detail == null) return NotFound(new { message = "Không tìm thấy chi tiết dự báo." });

            // The student API must apply the same peer privacy rule as the Razor
            // detail page and Predictions API; graph nodes can contain classmates' data.
            if (User.IsInRole("Student") && detail.EgoGraph is { } graph)
            {
                var peerIds = graph.Nodes.Where(n => n.NodeType == "peer").Select(n => n.Id).ToHashSet();
                graph.Nodes.RemoveAll(n => peerIds.Contains(n.Id));
                graph.Edges.RemoveAll(e => peerIds.Contains(e.Source) || peerIds.Contains(e.Target));
                graph.Summary.TotalNodes = graph.Nodes.Count;
                graph.Summary.TotalEdges = graph.Edges.Count;
                graph.Summary.IncludesPeers = false;
            }

            var marks = _grades.Read(id);
            var progress = _attendance.Read(id);
            var averageGrade = _grades.RoundedAverage(id, student.AssignmentGrade);

            return Ok(new
            {
                detail,
                isStudentView = User.IsInRole("Student"),
                averageGrade,
                marks = marks.Select(m => new
                {
                    m.Week,
                    m.Session,
                    m.Assignment,
                    m.Score,
                    m.IsLow
                }),
                attendance = new
                {
                    progress.Held,
                    progress.Present,
                    progress.Absent,
                    progress.LatestWeek,
                    progress.Summary,
                    progress.Warnings,
                    weeks = progress.Weeks
                }
            });
        }

        [Authorize(Roles = "Admin,Advisor")]
        [HttpPost("students/{id:int}/re-evaluate")]
        public async Task<IActionResult> ReEvaluate(int id)
        {
            var student = await _studentService.GetStudentByIdAsync(id);
            if (student == null) return NotFound();
            if (!User.CanAccessStudent(student)) return Forbid();

            await _studentService.ReEvaluateStudentRiskAsync(id);
            var updated = await _studentService.GetStudentByIdAsync(id);
            return Ok(new { message = $"Đã cập nhật đánh giá nguy cơ học tập cho {updated?.FullName}." });
        }

        [Authorize(Roles = "Admin,Advisor")]
        [HttpPost("students/{id:int}/interventions")]
        public async Task<IActionResult> AddIntervention(int id, [FromBody] PortalAddInterventionRequest req)
        {
            var student = await _studentService.GetStudentByIdAsync(id);
            if (student == null) return NotFound();
            if (!User.CanAccessStudent(student)) return Forbid();

            if (string.IsNullOrWhiteSpace(req.ActionType) || string.IsNullOrWhiteSpace(req.Notes))
                return BadRequest(new { message = "Vui lòng nhập hình thức và nội dung ghi chú can thiệp học vụ." });

            if (req.DueDate.HasValue && req.DueDate.Value <= DateOnly.FromDateTime(DateTime.Today))
                return BadRequest(new { message = "Hạn phản hồi phải sau ngày tạo nhật ký." });

            var advisorName = User.Identity?.Name ?? "Cố vấn";
            var baseRisk = !student.IsUnassessed ? (double?)student.RiskProbability : null;
            _interventions.Add(new InterventionLog
            {
                StudentId = id,
                AdvisorRole = StaffRole,
                AdvisorName = advisorName,
                ActionType = req.ActionType.Trim(),
                AdvisorNotes = req.Notes.Trim(),
                DueDate = req.DueDate,
                WarningBaseline = baseRisk,
                RiskAfter = baseRisk,
                RiskDelta = baseRisk.HasValue ? 0.0 : null
            });

            return Ok(new { message = "Đã lưu nhật ký can thiệp học vụ vào hồ sơ theo dõi sinh viên!" });
        }

        [Authorize(Roles = "Admin,Advisor")]
        [HttpPost("students/preview-package")]
        [RequestSizeLimit(10 * 1024 * 1024)]
        public IActionResult PreviewClassPackage([FromForm] IFormFile? workbook, [FromForm] string? targetClassName)
        {
            try
            {
                var pkg = AttendanceWorkbook.ReadFullClassPackage(workbook, targetClassName);
                var assigned = User.GetAssignedClasses();
                if (!User.IsInRole("Admin") && pkg.Students.Any(s => !assigned.Contains(s.ClassName)))
                {
                    return StatusCode(403, new { message = "Tệp chứa lớp học nằm ngoài phạm vi giảng viên được phân công phụ trách." });
                }

                return Ok(new
                {
                    sheets = pkg.DetectedSheets,
                    studentsCount = pkg.Students.Count,
                    classes = pkg.Students.Select(s => s.ClassName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    attendanceSessionsCount = pkg.AttendanceBatches.Count,
                    gradeBatchesCount = pkg.GradeBatches.Count,
                    totalGradeRows = pkg.GradeBatches.Sum(b => b.StudentGrades.Count),
                    assignments = pkg.GradeBatches.Select(b => new
                    {
                        sheet = b.SheetName,
                        session = b.Session,
                        assignment = b.AssignmentName,
                        records = b.StudentGrades.Count,
                        missedCount = b.StudentGrades.Values.Count(x => !x.Submitted),
                        lateCount = b.StudentGrades.Values.Count(x => x.IsLate)
                    }).ToArray(),
                    sampleStudents = pkg.Students.Take(8).Select(s => new
                    {
                        studentCode = s.StudentCode,
                        fullName = s.FullName,
                        className = s.ClassName,
                        email = s.Email,
                        gpaCumulative = s.PreviousGpa,
                        gpaLatest = s.LatestSemesterGpa
                    }).ToArray()
                });
            }
            catch (InvalidDataException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        [Authorize(Roles = "Student")]
        [HttpPost("interventions/{logId:int}/commit")]
        public IActionResult SubmitCommitment(int logId, [FromBody] PortalCommitmentRequest req)
        {
            var log = _interventions.Find(logId);
            if (log == null) return NotFound();
            if (log.StudentId != User.GetStudentId()) return Forbid();
            if (string.IsNullOrWhiteSpace(req.Commitment))
                return BadRequest(new { message = "Cần nhập nội dung cam kết." });
            if (!_interventions.Respond(logId, log.StudentId, req.Commitment))
                return Conflict(new { message = "Phiếu can thiệp đã hoàn tất." });

            return Ok(new { message = "Đã gửi cam kết khắc phục thành công." });
        }

        [Authorize(Roles = "Admin,Advisor")]
        [HttpPost("interventions/{logId:int}/complete")]
        public async Task<IActionResult> CompleteIntervention(int logId)
        {
            var log = _interventions.Find(logId);
            if (log == null) return NotFound();
            var student = await _studentService.GetStudentByIdAsync(log.StudentId);
            if (student == null || !User.CanAccessStudent(student)) return Forbid();

            if (!_interventions.Complete(logId, log.StudentId))
                return Conflict(new { message = "Chỉ có thể đánh dấu hoàn tất phiếu đã có cam kết từ sinh viên." });

            return Ok(new { message = "Đã đánh dấu hoàn tất phiếu can thiệp." });
        }
    }
}
