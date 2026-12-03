using System.Net;
using System.Net.Mail;
using System.Text;
using GNN_EduGuard.Models;

namespace GNN_EduGuard.Services
{
    public class GmailSmtpEmailService : IEmailService
    {
        private readonly WeeklyAttendanceStore _register;
        private readonly AssignmentGradeStore _grades;
        private readonly IConfiguration _configuration;
        private readonly ILogger<GmailSmtpEmailService> _logger;

        public GmailSmtpEmailService(
            IConfiguration configuration,
            ILogger<GmailSmtpEmailService> logger,
            WeeklyAttendanceStore register,
            AssignmentGradeStore grades)
        {
            _configuration = configuration;
            _logger = logger;
            _register = register;
            _grades = grades;
        }

        public static string FormatWarningSnapshot(
            Student student,
            WeeklyAttendanceStore register,
            AssignmentGradeStore? grades = null,
            double? probabilityOverride = null,
            bool historical = false,
            string? outcomeDescription = null)
        {
            var prob = probabilityOverride ?? student.RiskProbability;
            var riskPct = (int)Math.Round(prob * 100);
            var level = MockStudentService.ClassifyRisk(prob);
            var riskLabel = level switch
            {
                RiskLevel.HighRisk => "Nguy cơ cao",
                RiskLevel.Moderate => "Nguy cơ vừa",
                _ => "An toàn"
            };
            var weekly = register.Read(student.Id);
            var exactAvg = grades?.ExactAverage(student.Id);
            var avgGradeText = exactAvg.HasValue
                ? $"{exactAvg.Value:0.##}/10"
                : (student.HasAssignmentGrade ? $"{student.AssignmentScore10:0.##}/10" : "Chưa có đợt chấm");
            var completion = grades != null
                ? grades.ReadCompletion(student.Id, student.ClassName, student.CompletedAssignments, student.TotalAssignments)
                : (Completed: student.CompletedAssignments, Total: student.TotalAssignments);
            var missingCount = Math.Max(0, completion.Total - completion.Completed);
            var missingText = completion.Total == 0
                ? ""
                : (missingCount > 0 ? $" (vắng/chưa nộp {missingCount} bài → tính 0đ)" : " (đã làm đủ)");
            var lowMarks = grades?.Read(student.Id).Where(m => m.IsLow).ToList();
            var lowMarkText = lowMarks is { Count: > 0 }
                ? $" (Bài dưới 5: {string.Join(", ", lowMarks.Select(m => $"{m.Assignment} {(m.Submitted ? $"{m.Score}/10" : "0/10 [Vắng/Chưa nộp]")}" ))})"
                : string.Empty;
            var attDetail = weekly.Held > 0
                ? weekly.Summary
                : $"{AttendanceProgress.FormatNum(student.AttendedSessions)}/{student.TotalSessions} buổi";
            if (!string.IsNullOrWhiteSpace(weekly.Warnings))
                attDetail += $" · {weekly.Warnings}";
            var latePct = (int)Math.Round(student.LateSubmissionRate * 100);
            var topFactor = string.IsNullOrWhiteSpace(student.TopRiskFactor)
                ? "Cần theo dõi thêm chuyên cần và tiến độ bài tập"
                : student.TopRiskFactor;

            var gpaText = student.HasPreviousGpa
                ? $"GPA TB các kỳ: {student.GpaBefore:F2}/4.00 · GPA kỳ gần nhất: {(student.HasLatestSemesterGpa ? student.LatestSemesterGpa : student.GpaBefore):F2}/4.00"
                : "Chưa có GPA đầu vào";

            var outcomes = historical ? null : outcomeDescription ?? student.OutcomeRisks?.Description ?? WarningOutcomes.Missing;
            return string.Join("\n", new[]
            {
                $"Mức cảnh báo: {riskLabel} ({riskPct}% xác suất nguy cơ học tập)",
                outcomes,
                $"Chuyên cần (Có mặt 1Đ, Đi muộn -0.5Đ): {attDetail}",
                $"Tiến độ Kiểm tra & Bài tập LMS: {completion.Completed}/{completion.Total} bài{missingText} · Nộp muộn: {latePct}%",
                $"Điểm TB Kiểm tra & LMS: {avgGradeText}{lowMarkText} · {gpaText}",
                $"Yếu tố rủi ro chính: {topFactor}",
                "Lưu ý quy chế: Sinh viên mất từ 2/9 buổi học trở lên (< 80% chuyên cần) sẽ thuộc diện nguy cơ cấm thi cuối kỳ."
            }.Where(line => line != null));
        }

        public async Task<BulkEmailResult> SendBulkWarningEmailsAsync(
            IEnumerable<Student> students,
            string? advisorNote = null)
        {
            var studentList = students.ToList();
            var result = new BulkEmailResult { TotalTargets = studentList.Count };

            bool dryRun = string.Equals(_configuration["Smtp:DryRun"], "true", StringComparison.OrdinalIgnoreCase);
            var host = _configuration["Smtp:Host"] ?? "smtp.gmail.com";
            var port = int.TryParse(_configuration["Smtp:Port"], out var parsedPort) ? parsedPort : 587;
            var senderName = _configuration["Smtp:SenderName"] ?? "GNN-EduGuard Cố vấn Học tập";
            var senderEmail = (_configuration["Smtp:Email"] ?? string.Empty).Trim();
            var appPassword = (_configuration["Smtp:AppPassword"] ?? string.Empty).Replace(" ", string.Empty).Trim();

            if (!dryRun && (string.IsNullOrWhiteSpace(senderEmail) || string.IsNullOrWhiteSpace(appPassword)))
            {
                result.FailedCount = studentList.Count;
                result.Errors.Add("Chưa cấu hình Mật khẩu ứng dụng Gmail (Smtp__AppPassword) trong file .env.");
                return result;
            }

            using var smtpClient = dryRun ? null : new SmtpClient(host, port)
            {
                EnableSsl = true,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false,
                Credentials = new NetworkCredential(senderEmail, appPassword),
                Timeout = 20000
            };

            foreach (var student in studentList)
            {
                var targetEmail = student.Email?.Trim();
                if (string.IsNullOrWhiteSpace(targetEmail))
                {
                    result.FailedCount++;
                    result.Errors.Add($"{student.StudentCode} ({student.FullName}): Chưa có email đăng ký.");
                    continue;
                }

                try
                {
                    var subject = $"[GNN-EduGuard] Cảnh báo Sớm Học vụ (Buổi {student.TotalSessions}) - {student.FullName} ({student.StudentCode})";
                    var outcomes = student.OutcomeRisks?.Description ?? WarningOutcomes.Missing;
                    var snapshot = FormatWarningSnapshot(student, _register, _grades, outcomeDescription: outcomes);
                    var htmlBody = BuildHtmlWarningBody(student, advisorNote, outcomes);

                    if (!dryRun && smtpClient != null)
                    {
                        using var message = new MailMessage
                        {
                            From = new MailAddress(senderEmail, senderName, Encoding.UTF8),
                            Subject = subject,
                            SubjectEncoding = Encoding.UTF8,
                            Body = htmlBody,
                            BodyEncoding = Encoding.UTF8,
                            IsBodyHtml = true
                        };
                        message.To.Add(new MailAddress(targetEmail, student.FullName, Encoding.UTF8));
                        await smtpClient.SendMailAsync(message);
                    }

                    result.SentWarningContent[student.Id] = snapshot;
                    result.SentStudentIds.Add(student.Id);
                    result.SentCount++;
                }
                catch (Exception ex)
                {
                    result.FailedCount++;
                    _logger.LogWarning(ex, "Failed to send warning email to {StudentCode} ({Email})", student.StudentCode, targetEmail);
                    result.Errors.Add($"{student.StudentCode} ({targetEmail}): {ex.Message}");
                }
            }

            return result;
        }

        private string BuildHtmlWarningBody(Student student, string? advisorNote, string outcomes)
        {
            var weekly = _register.Read(student.Id);
            var completion = _grades.ReadCompletion(student.Id, student.ClassName, student.CompletedAssignments, student.TotalAssignments);
            var missingCount = Math.Max(0, completion.Total - completion.Completed);
            var completionText = missingCount > 0
                ? $"{completion.Completed}/{completion.Total} bài (vắng/chưa nộp {missingCount} bài → 0đ)"
                : $"{completion.Completed}/{completion.Total} bài";
            var exactAvg = _grades.ExactAverage(student.Id);
            var avgGradeText = exactAvg.HasValue
                ? $"{exactAvg.Value:0.##}/10"
                : (student.HasAssignmentGrade ? $"{student.AssignmentScore10:0.##}/10" : "Chưa có");
            var latePct = (int)Math.Round(student.LateSubmissionRate * 100);
            var riskPct = (int)Math.Round(student.RiskProbability * 100);
            var riskLabel = student.RiskLevel switch
            {
                RiskLevel.HighRisk => "Nguy cơ cao",
                RiskLevel.Moderate => "Nguy cơ vừa",
                _ => "An toàn"
            };
            var riskColor = student.RiskLevel switch
            {
                RiskLevel.HighRisk => "#dc2626",
                RiskLevel.Moderate => "#d97706",
                _ => "#16a34a"
            };
            var topFactor = string.IsNullOrWhiteSpace(student.TopRiskFactor)
                ? "Cần theo dõi thêm chuyên cần và tiến độ học tập"
                : WebUtility.HtmlEncode(student.TopRiskFactor);

            var noteSection = string.IsNullOrWhiteSpace(advisorNote)
                ? string.Empty
                : $@"<div style=""margin-top:16px;padding:12px 14px;background:#eff6ff;border-left:4px solid #2563eb;border-radius:6px;"">
                        <strong style=""color:#1e40af;"">Thông tin hỗ trợ học tập</strong><br/>
                        <span>{WebUtility.HtmlEncode(advisorNote.Trim()).Replace("\n", "<br/>")}</span>
                     </div>";

            return $@"
<div style=""font-family:Segoe UI,Arial,sans-serif;max-width:620px;margin:0 auto;border:1px solid #e5e7eb;border-radius:10px;overflow:hidden;color:#1f2937;"">
  <div style=""background:#dc2626;color:#ffffff;padding:16px 22px;"">
    <h2 style=""margin:0;font-size:18px;"">Cảnh báo Sớm Học vụ (Buổi {student.TotalSessions}) — GNN-EduGuard</h2>
  </div>
  <div style=""padding:20px 22px;line-height:1.6;"">
    <p style=""margin-top:0;"">Kính gửi sinh viên <strong>{WebUtility.HtmlEncode(student.FullName)}</strong> (MSSV: <strong>{WebUtility.HtmlEncode(student.StudentCode)}</strong> - Lớp: <strong>{WebUtility.HtmlEncode(student.ClassName)}</strong>),</p>
    <p>Hệ thống Cảnh báo Sớm <strong>GNN-EduGuard</strong> ghi nhận tình hình học tập ngay sau <strong>Buổi {student.TotalSessions}</strong> của bạn đang ở mức:
      <span style=""display:inline-block;padding:2px 10px;border-radius:999px;background:{riskColor};color:#fff;font-weight:600;font-size:13px;"">{riskLabel}</span>
      (Xác suất nguy cơ theo mô hình GNN: <strong>{riskPct}%</strong>).
    </p>
    <p>{WebUtility.HtmlEncode(outcomes)}</p>
    <table style=""width:100%;border-collapse:collapse;margin:14px 0;font-size:14px;"">
      <tr><td style=""padding:8px 12px;border:1px solid #e5e7eb;"">Điểm TB Kiểm tra &amp; LMS</td><td style=""padding:8px 12px;border:1px solid #e5e7eb;font-weight:600;"">{avgGradeText}</td></tr>
      <tr style=""background:#f9fafb;""><td style=""padding:8px 12px;border:1px solid #e5e7eb;"">Chuyên cần (Đi muộn -0.5Đ)</td><td style=""padding:8px 12px;border:1px solid #e5e7eb;font-weight:600;"">{weekly.Summary}. {weekly.Warnings}</td></tr>
      <tr><td style=""padding:8px 12px;border:1px solid #e5e7eb;"">GPA TB các kỳ / Kỳ gần nhất</td><td style=""padding:8px 12px;border:1px solid #e5e7eb;font-weight:600;"">{student.GpaBefore:F2} / {(student.HasLatestSemesterGpa ? student.LatestSemesterGpa : student.GpaBefore):F2}</td></tr>
      <tr style=""background:#f9fafb;""><td style=""padding:8px 12px;border:1px solid #e5e7eb;"">Bài kiểm tra &amp; LMS đã làm</td><td style=""padding:8px 12px;border:1px solid #e5e7eb;font-weight:600;"">{completionText}</td></tr>
      <tr><td style=""padding:8px 12px;border:1px solid #e5e7eb;"">Tỷ lệ nộp bài muộn</td><td style=""padding:8px 12px;border:1px solid #e5e7eb;font-weight:600;"">{latePct}%</td></tr>
      <tr style=""background:#f9fafb;""><td style=""padding:8px 12px;border:1px solid #e5e7eb;"">Yếu tố rủi ro chính</td><td style=""padding:8px 12px;border:1px solid #e5e7eb;"">{topFactor}</td></tr>
    </table>
    {noteSection}
    <p style=""margin-top:16px;font-size:13px;color:#b91c1c;background:#fef2f2;padding:10px 12px;border-radius:6px;"">
      <strong>Lưu ý quy chế:</strong> Có mặt tính 1.0 buổi, đi muộn trừ 0.5 buổi, vắng kiểm tra/bài tập quá hạn tính 0 điểm. Mất từ 2/9 buổi học trở lên (&lt; 80%) sẽ bị cấm thi cuối kỳ.
    </p>
    <p style=""margin-bottom:0;color:#4b5563;font-size:13px;"">Trân trọng,<br/><strong>Cố vấn Học tập - Hệ thống GNN-EduGuard</strong></p>
  </div>
</div>";
        }
    }
}
