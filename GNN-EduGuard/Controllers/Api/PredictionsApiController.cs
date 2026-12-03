using System.Net.Http.Json;
using System.Globalization;
using System.Text;
using System.Text.Json;
using GNN_EduGuard.Models;
using GNN_EduGuard.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GNN_EduGuard.Controllers.Api
{
    public class ChatHistoryTurnDto
    {
        public string Role { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
    }

    public class AgentChatRequestDto
    {
        public int? StudentId { get; set; }
        public string Message { get; set; } = string.Empty;
        public List<ChatHistoryTurnDto>? History { get; set; }
    }

    public class WhatIfRequestDto
    {
        public double AttendedSessions { get; set; }
        public int TotalSessions { get; set; } = 9;
        public double AssignmentScore10 { get; set; }
        public double SubmissionRate { get; set; } = 1.0;
        public double LateSubmissionRate { get; set; }
    }

    [ApiController]
    [Authorize]
    [Route("api/[controller]")]
    public class PredictionsApiController : ControllerBase
    {
        private readonly IStudentService _studentService;
        private readonly IHttpClientFactory _httpClientFactory;

        public PredictionsApiController(IStudentService studentService, IHttpClientFactory httpClientFactory)
        {
            _studentService = studentService;
            _httpClientFactory = httpClientFactory;
        }

        // GET: api/predictionsapi/dashboard
        [HttpGet("dashboard")]
        [Authorize(Roles = "Admin,Advisor")]
        public async Task<IActionResult> GetDashboardSummary([FromServices] InterventionStore interventions)
        {
            var data = await _studentService.GetDashboardDataAsync();
            if (User.IsInRole("Advisor"))
                data.ApplyStudentScope(User.FilterByRoleScope(await _studentService.GetAllStudentsAsync()), interventions);

            return Ok(data);
        }

        // GET: api/predictionsapi/students
        [HttpGet("students")]
        [Authorize(Roles = "Admin,Advisor")]
        public async Task<IActionResult> GetStudents([FromQuery] string? search, [FromQuery] RiskLevel? riskFilter)
        {
            var students = await _studentService.GetAllStudentsAsync(search, riskFilter);
            return Ok(User.FilterByRoleScope(students));
        }

        // GET: api/predictionsapi/students/1
        [HttpGet("students/{id}")]
        public async Task<IActionResult> GetStudentDetail(int id)
        {
            var student = await _studentService.GetStudentByIdAsync(id);
            if (student == null) return NotFound();
            if (!User.CanAccessStudent(student)) return Forbid();
            var detail = await _studentService.GetStudentRiskDetailAsync(id);
            if (detail == null) return NotFound(new { message = $"Không tìm thấy sinh viên ID {id}" });

            if (User.IsInRole("Student") && detail.EgoGraph != null)
            {
                var peerIds = detail.EgoGraph.Nodes.Where(n => n.NodeType == "peer").Select(n => n.Id).ToHashSet();
                detail.EgoGraph.Nodes.RemoveAll(n => peerIds.Contains(n.Id));
                detail.EgoGraph.Edges.RemoveAll(e => peerIds.Contains(e.Source) || peerIds.Contains(e.Target));
                detail.EgoGraph.Summary.TotalNodes = detail.EgoGraph.Nodes.Count;
                detail.EgoGraph.Summary.TotalEdges = detail.EgoGraph.Edges.Count;
                detail.EgoGraph.Summary.IncludesPeers = false;
            }
            return Ok(detail);
        }

        // GET: api/predictionsapi/ego-graph/1
        [HttpGet("ego-graph/{id}")]
        public async Task<IActionResult> GetStudentEgoGraph(int id)
        {
            var student = await _studentService.GetStudentByIdAsync(id);
            if (student == null) return NotFound();
            if (!User.CanAccessStudent(student)) return Forbid();
            var detail = await _studentService.GetStudentRiskDetailAsync(id);
            if (detail?.EgoGraph == null) return NotFound(new { message = "Chưa có dữ liệu đồ thị tương tác." });

            if (User.IsInRole("Student"))
            {
                var peerIds = detail.EgoGraph.Nodes.Where(n => n.NodeType == "peer").Select(n => n.Id).ToHashSet();
                detail.EgoGraph.Nodes.RemoveAll(n => peerIds.Contains(n.Id));
                detail.EgoGraph.Edges.RemoveAll(e => peerIds.Contains(e.Source) || peerIds.Contains(e.Target));
                detail.EgoGraph.Summary.TotalNodes = detail.EgoGraph.Nodes.Count;
                detail.EgoGraph.Summary.TotalEdges = detail.EgoGraph.Edges.Count;
                detail.EgoGraph.Summary.IncludesPeers = false;
            }
            return Ok(detail.EgoGraph);
        }

        // POST: api/predictionsapi/what-if/1
        [HttpPost("what-if/{id}")]
        public async Task<IActionResult> SimulateWhatIf(
            int id,
            [FromBody] WhatIfRequestDto req,
            [FromServices] WeeklyAttendanceStore register,
            [FromServices] AssignmentGradeStore grades)
        {
            if (User.IsInRole("Student") && id != User.GetStudentId())
                return Forbid();

            var student = await _studentService.GetStudentByIdAsync(id);
            if (student == null) return NotFound();
            if (!User.CanAccessStudent(student)) return Forbid();

            int simTotal = Math.Clamp(req.TotalSessions, 1, 9);
            double simAtt = Math.Clamp(req.AttendedSessions, 0.0, simTotal);
            double simScore100 = Math.Clamp(req.AssignmentScore10 * 10.0, 0.0, 100.0);
            double simSub = Math.Clamp(req.SubmissionRate, 0.0, 1.0);
            double simLate = Math.Clamp(req.LateSubmissionRate, 0.0, 1.0);

            var progress = register.Read(id);
            var marks = grades.Read(id);
            var completion = grades.ReadCompletion(id, student.ClassName, student.CompletedAssignments, student.TotalAssignments);

            int curTotal = progress.Held > 0 ? progress.Held : Math.Max(1, student.TotalSessions);
            double curAtt = progress.Held > 0 ? progress.Present : student.AttendedSessions;
            double curScore100 = marks.Count > 0 ? (double)(10m * marks.Average(m => m.Score)) : student.AssignmentAverageScore;
            double curSub = completion.Total > 0 ? (double)completion.Completed / completion.Total : student.SubmissionRate;
            double curLate = marks.Count > 0 ? grades.ReadLateRate(id) : student.LateSubmissionRate;
            double gpaCum = student.HasPreviousGpa ? student.GpaBefore : 2.60;
            double gpaLat = student.HasLatestSemesterGpa ? student.LatestSemesterGpa : gpaCum;

            try
            {
                var client = _httpClientFactory.CreateClient("AiEngine");
                var resp = await client.PostAsJsonAsync($"/api/predict/what-if/{id}", new
                {
                    attended_sessions = simAtt,
                    total_sessions = simTotal,
                    assignment_average_score = simScore100,
                    submission_rate = simSub,
                    late_submission_rate = simLate,
                    gpa_cumulative = gpaCum,
                    gpa_latest = gpaLat,
                    current_attended_sessions = Math.Clamp(curAtt, 0, curTotal),
                    current_total_sessions = Math.Clamp(curTotal, 1, 9),
                    current_assignment_average_score = curScore100,
                    current_submission_rate = curSub,
                    current_late_submission_rate = curLate,
                    allow_dynamic_node = true
                });
                if (resp.IsSuccessStatusCode)
                {
                    var json = await resp.Content.ReadFromJsonAsync<JsonElement>();
                    return Ok(json);
                }
            }
            catch
            {
                // Fallback counterfactual computation when Python service is unreachable
            }

            double attRate = simAtt / simTotal;
            double absent = Math.Round(Math.Max(0, simTotal - simAtt), 2);
            double maximumFinalAttendance = (simAtt + Math.Max(0, 9 - simTotal)) / 9.0;
            bool examBan = maximumFinalAttendance < 0.80;
            bool earlyWarn = !examBan && (absent >= 1.0 || attRate < 0.80);
            double attRisk = Math.Max(0, 0.88 - attRate) * 0.55 + (examBan ? 0.22 : (earlyWarn ? 0.12 : 0.0));
            double scoreRisk = Math.Max(0, 72.0 - simScore100) / 115.0 + simLate * 0.18 + Math.Max(0, 1.0 - simSub) * 0.12;
            double gpaDrop = Math.Max(0, gpaCum - gpaLat);
            double gpaRisk = Math.Max(0, 2.50 - gpaLat) * 0.16 + Math.Max(0, 2.50 - gpaCum) * 0.12 + gpaDrop * 0.10;
            double simProb = Math.Round(Math.Clamp(0.10 + attRisk + scoreRisk + gpaRisk, 0.04, 0.98), 4);
            string simLevel = simProb >= 0.70 ? "High" : (simProb >= 0.40 ? "Medium" : "Low");

            var guidance = new List<string>
            {
                examBan
                    ? $"Theo ngưỡng cấu hình 80%: kể cả tham dự đủ {Math.Max(0, 9 - simTotal)} buổi còn lại, điểm chuyên cần tối đa là {Math.Round(maximumFinalAttendance * 100, 2)}%. Cần trao đổi giảng viên; đây không phải quyết định cấm thi chính thức."
                    : $"Chuyên cần hiện tại {AttendanceProgress.FormatNum(simAtt)}/{simTotal} buổi ({Math.Round(attRate * 100)}%); tối đa cuối học phần có thể đạt {Math.Round(maximumFinalAttendance * 100, 2)}%. Điều kiện dự thi chính thức cần được giảng viên xác nhận.",
                simScore100 < 60
                    ? $"Nên nâng điểm mục tiêu kiểm tra & bài tập từ {simScore100 / 10.0:0.0}/10 lên tối thiểu 6.5–7.5/10."
                    : $"Điểm mục tiêu {simScore100 / 10.0:0.0}/10 giúp cải thiện tích cực mức độ an toàn."
            };

            return Ok(new
            {
                student_id = id,
                current_risk = Math.Round(student.RiskProbability, 4),
                simulated_risk = simProb,
                simulated_level = simLevel,
                risk_delta = Math.Round(simProb - student.RiskProbability, 4),
                attendance_rate = Math.Round(attRate, 3),
                attended_sessions = simAtt,
                total_sessions = simTotal,
                absent_sessions = absent,
                exam_ban_risk = examBan,
                safe_reached = simProb < 0.40 && !examBan,
                guidance
            });
        }

        // POST: api/predictionsapi/consult/1
        [HttpPost("consult/{id}")]
        public async Task<IActionResult> ConsultStudentWithAgent(int id, [FromServices] WeeklyAttendanceStore register, [FromServices] AssignmentGradeStore grades)
        {
            var student = await _studentService.GetStudentByIdAsync(id);
            if (student == null) return NotFound();
            if (!User.IsInRole("Admin") && !User.IsInRole("Advisor")) return Forbid();
            if (!User.CanAccessStudent(student)) return Forbid();
            if (student.IsUnassessed && student.TotalSessions == 0 && !student.HasAssignmentGrade)
                return UnprocessableEntity(new { message = "Sinh viên mới nhập chưa có dữ liệu buổi học hoặc bài kiểm tra nào để tư vấn." });

            var attendance = register.Read(id);
            var marks = grades.Read(id);
            var completion = grades.ReadCompletion(id, student.ClassName, student.CompletedAssignments, student.TotalAssignments);
            var held = attendance.Held > 0 ? attendance.Held : Math.Max(1, student.TotalSessions);
            var present = attendance.Held > 0 ? attendance.Present : student.AttendedSessions;
            var payload = new
            {
                student_id = id,
                name = student.FullName,
                gpa = student.GpaBefore,
                gpa_latest = student.HasLatestSemesterGpa ? student.LatestSemesterGpa : student.GpaBefore,
                attendance_rate = held > 0 ? present / held : 0,
                assignment_average_score = marks.Count > 0 ? (double)(10 * marks.Average(m => m.Score)) : student.AssignmentAverageScore,
                total_sessions = held,
                submission_rate = $"{completion.Completed}/{completion.Total} bài đã làm (trễ {(int)(student.LateSubmissionRate * 100)}%)",
                allow_dynamic_node = true
            };

            try
            {
                var client = _httpClientFactory.CreateClient("AiEngine");
                var resp = await client.PostAsJsonAsync($"/api/agent/consult/{id}", payload);
                resp.EnsureSuccessStatusCode();
                var json = await resp.Content.ReadFromJsonAsync<JsonElement>();
                return Ok(json);
            }
            catch (Exception)
            {
                return StatusCode(503, new { error = "Dịch vụ AI tạm thời chưa sẵn sàng. Vui lòng thử lại sau." });
            }
        }

        // POST: api/predictionsapi/chat
        [HttpPost("chat")]
        public async Task<IActionResult> ChatWithAgent(
            [FromBody] AgentChatRequestDto req,
            [FromServices] WeeklyAttendanceStore register,
            [FromServices] AssignmentGradeStore grades)
        {
            if (string.IsNullOrWhiteSpace(req.Message) || req.Message.Length > 2000 || req.History?.Count > 20)
                return BadRequest(new { error = "Vui lòng nhập nội dung câu hỏi." });

            var viewerRole = User.IsInRole("Admin") ? "Admin" : (User.IsInRole("Student") ? "Student" : "Advisor");
            var viewerName = User.Identity?.Name ?? string.Empty;

            try
            {
                var client = _httpClientFactory.CreateClient("AiEngine");
                object? facts = null;
                object? scopeTotals = null;
                object? scopeStudents = null;
                string? scopeSummary = null;
                var buildFacts = (Student s) =>
                {
                    var progress = register.Read(s.Id);
                    var completion = grades.ReadCompletion(s.Id, s.ClassName, s.CompletedAssignments, s.TotalAssignments);
                    var exactGrade = grades.ExactAverage(s.Id);
                    var hasGrade = exactGrade.HasValue || s.HasAssignmentGrade;
                    return new
                    {
                        name = s.FullName,
                        student_code = s.StudentCode,
                        class_name = s.ClassName,
                        attended = progress.Held > 0 ? progress.Present : s.AttendedSessions,
                        total = progress.Held > 0 ? progress.Held : s.TotalSessions,
                        attendance_warning = progress.Warnings,
                        grade = hasGrade ? (double?)(exactGrade ?? (decimal)s.AssignmentScore10) : null,
                        has_grade = hasGrade,
                        completed_assignments = completion.Completed,
                        total_assignments = completion.Total,
                        gpa = s.HasPreviousGpa ? (double?)s.GpaBefore : null,
                        gpa_latest = s.HasLatestSemesterGpa ? (double?)s.LatestSemesterGpa : null,
                        late_rate = s.LateSubmissionRate,
                        risk = s.IsUnassessed ? (double?)null : s.RiskProbability,
                        risk_level = s.RiskLevel switch
                        {
                            RiskLevel.HighRisk => "High",
                            RiskLevel.Moderate => "Medium",
                            RiskLevel.Safe => "Low",
                            _ => "Unassessed"
                        },
                        top_risk_factor = s.TopRiskFactor
                    };
                };

                if (User.IsInRole("Student") || req.StudentId.HasValue)
                {
                    var id = req.StudentId ?? User.GetStudentId();
                    if (User.IsInRole("Student") && id != User.GetStudentId()) return Forbid();
                    var student = await _studentService.GetStudentByIdAsync(id);
                    if (student == null || !User.CanAccessStudent(student)) return Forbid();
                    facts = buildFacts(student);
                }
                else
                {
                    // Counts cover the entire authorized scope; only the relevant top eight are serialized.
                    var scoped = User.FilterByRoleScope(await _studentService.GetAllStudentsAsync());
                    var rows = scoped.Select(buildFacts).ToList();
                    scopeTotals = new
                    {
                        total_students = rows.Count,
                        high_risk = rows.Count(s => s.risk_level == "High"),
                        moderate = rows.Count(s => s.risk_level == "Medium"),
                        safe = rows.Count(s => s.risk_level == "Low"),
                        unassessed = rows.Count(s => s.risk_level == "Unassessed"),
                        missing_assignments = rows.Count(s => s.completed_assignments < s.total_assignments),
                        absent = rows.Count(s => s.total > 0 && s.attended < s.total)
                    };
                    var question = NormalizeAcademicQuestion(req.Message);
                    var prioritized = rows.OrderByDescending(s => s.risk ?? -1);
                    if (new[] { "thieu bai", "thieu nhieu bai", "chua lam bai", "bai tap nhat" }.Any(question.Contains))
                        prioritized = rows.OrderByDescending(s => s.total_assignments - s.completed_assignments).ThenByDescending(s => s.risk ?? -1);
                    else if (new[] { "vang hoc", "vang nhieu", "nguy co cam thi", "bi cam thi" }.Any(question.Contains))
                        prioritized = rows.OrderByDescending(s => s.total - s.attended).ThenByDescending(s => s.risk ?? -1);
                    else if (question.Contains("nguy co cao"))
                        prioritized = rows.OrderByDescending(s => s.risk_level == "High").ThenByDescending(s => s.risk ?? -1);
                    var selected = prioritized.Take(8).ToArray();
                    scopeStudents = selected;
                    var summary = new StringBuilder();
                    summary.AppendLine($"Danh sách ưu tiên rút gọn {selected.Length}/{rows.Count} sinh viên; dùng scope_totals cho mọi thống kê toàn phạm vi.");
                    foreach (var s in selected)
                    {
                        var grade = s.grade.HasValue ? $"{s.grade:0.##}/10" : "chưa có điểm";
                        summary.AppendLine($"- {s.name} ({s.student_code}, {s.class_name}): điểm danh {AttendanceProgress.FormatNum(s.attended)}/{s.total}, bài tập {s.completed_assignments}/{s.total_assignments}, {grade}, mức {s.risk_level}.");
                    }
                    scopeSummary = summary.ToString().Trim();
                }

                var historyPayload = req.History?
                    .Where(h => (h.Role == "user" || h.Role == "assistant") && !string.IsNullOrWhiteSpace(h.Content))
                    .TakeLast(4)
                    .Select(h =>
                    {
                        var trimmed = h.Content.Trim();
                        return new { role = h.Role, content = trimmed.Length > 450 ? trimmed[..450] : trimmed };
                    })
                    .ToList();

                var resp = await client.PostAsJsonAsync("/api/agent/chat", new
                {
                    message = req.Message,
                    student_facts = facts,
                    scope_summary = scopeSummary,
                    scope_totals = scopeTotals,
                    scope_students = scopeStudents,
                    viewer_role = viewerRole,
                    viewer_name = viewerName,
                    history = historyPayload
                });
                resp.EnsureSuccessStatusCode();
                var json = await resp.Content.ReadFromJsonAsync<JsonElement>();
                return Ok(json);
            }
            catch (Exception)
            {
                return StatusCode(503, new { error = "Dịch vụ AI tạm thời chưa sẵn sàng. Vui lòng thử lại sau." });
            }
        }
        private static string NormalizeAcademicQuestion(string question) =>
            string.Concat(question.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
    }
}
