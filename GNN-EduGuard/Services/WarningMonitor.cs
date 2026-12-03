using System.Collections.Concurrent;
using System.Security.Cryptography;
using GNN_EduGuard.Models;

namespace GNN_EduGuard.Services;

public sealed class WarningMonitor(
    InterventionStore interventions,
    IEmailService email,
    WeeklyAttendanceStore attendance,
    AssignmentGradeStore grades,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<WarningMonitor> logger)
{
    private readonly ConcurrentDictionary<int, DateTime> retryAfter = new();

    private bool ShouldAttemptLiveSmtp(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return false;
        if (string.Equals(configuration["Smtp:DryRun"], "true", StringComparison.OrdinalIgnoreCase)) return false;
        var sender = configuration["Smtp:Email"];
        var pwd = configuration["Smtp:AppPassword"];
        if (string.IsNullOrWhiteSpace(sender) || string.IsNullOrWhiteSpace(pwd)) return false;

        // Tránh gửi thật vào các địa chỉ email giả lập trong bộ dữ liệu demo/kiểm thử để không bị bounce Gmail
        var mail = address.Trim().ToLowerInvariant();
        if (mail.StartsWith("demo.") || mail.EndsWith("@edu.vn") || mail.EndsWith("@example.com") || mail.EndsWith("@student.edu.vn"))
            return false;

        return true;
    }

    // Gọi ngay sau mỗi lần nhập điểm danh / điểm kiểm tra / bài tập LMS từng tuần (Buổi 1 -> Buổi 9)
    public Task CheckAsync(Student student)
    {
        var now = clock.GetLocalNow().DateTime;
        var previous = interventions.ReviewWarning(student, now);
        student.FollowUpLevel = previous?.FollowUpLevel ?? RiskLevel.Safe;

        if (student.IsUnassessed || student.RiskLevel is RiskLevel.Safe or RiskLevel.Unassessed)
            return Task.CompletedTask;

        // Nếu đã có cảnh báo đang mở ở cùng mức (hoặc cao hơn), không tạo trùng trong cùng đợt;
        // nhưng nếu tuần trước ở mức Nguy cơ vừa mà tuần này tăng vọt lên Nguy cơ cao (>= 70% vs baseline < 70%) thì phát cảnh báo nâng cấp ngay!
        if (previous != null && previous.ReviewedAt == null)
        {
            bool escalatedToHigh = student.RiskLevel == RiskLevel.HighRisk && (previous.WarningBaseline ?? 0) < 0.70;
            if (!escalatedToHigh)
                return Task.CompletedTask;
        }

        var sessionLabel = student.TotalSessions > 0 ? $"Buổi {student.TotalSessions}" : "Đánh giá sớm";
        const string instructions = "Hệ thống phát hiện sớm nguy cơ ngay trong tuần học hiện tại. Sinh viên có thể gửi cam kết trong hồ sơ hoặc mục “Phản hồi cảnh báo”.";
        var note = previous?.ReviewedAt != null && previous.FollowUpLevel == RiskLevel.HighRisk
            ? $"{previous.ReviewNote} {instructions}"
            : instructions;

        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var snapshot = GmailSmtpEmailService.FormatWarningSnapshot(student, attendance, grades);

        interventions.Add(new InterventionLog
        {
            StudentId = student.Id,
            AdvisorRole = "System",
            AdvisorName = "EduGuard AI",
            ActionType = $"Cảnh báo Sớm AI Tự động ({sessionLabel})",
            AdvisorNotes = note,
            WarningContent = snapshot,
            CreatedAt = now,
            DueDate = DateOnly.FromDateTime(now.AddDays(7)),
            WarningBaseline = student.RiskProbability,
            FollowUpLevel = student.FollowUpLevel,
            ReplyCodeHash = InterventionStore.HashReplyCode(code)
        });

        // Nếu là email thật và SMTP sẵn sàng thì gửi Gmail bất đồng bộ ở nền (không chặn thao tác nhập điểm của giảng viên)
        if (ShouldAttemptLiveSmtp(student.Email) &&
            (!retryAfter.TryGetValue(student.Id, out var retry) || now >= retry))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var res = await email.SendBulkWarningEmailsAsync([student], $"{note}\nMã phản hồi dùng một lần: {code}");
                    if (!res.SentStudentIds.Contains(student.Id))
                    {
                        retryAfter[student.Id] = clock.GetLocalNow().DateTime.AddMinutes(5);
                    }
                    else
                    {
                        retryAfter.TryRemove(student.Id, out _);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Background warning email failed for {StudentId}", student.Id);
                }
            });
        }

        return Task.CompletedTask;
    }
}

public sealed class WarningMonitorWorker(IServiceScopeFactory scopes, ILogger<WarningMonitorWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var students = scope.ServiceProvider.GetRequiredService<IStudentService>();
                foreach (var student in await students.GetAllStudentsAsync())
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    if (student.IsUnassessed && student.TotalSessions == 0 && !student.HasAssignmentGrade)
                        continue;
                    try { await students.ReEvaluateStudentRiskAsync(student.Id); }
                    catch (Exception ex) { logger.LogError(ex, "Lỗi theo dõi sinh viên {StudentId}", student.Id); }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Lỗi tải danh sách theo dõi");
            }
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        }
    }
}
