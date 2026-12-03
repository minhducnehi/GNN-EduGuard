using GNN_EduGuard.Data;
using GNN_EduGuard.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace GNN_EduGuard.Services;

public record AttendanceWeek(int Week, int Held, double Present, int LateCount = 0);

public record AttendanceProgress(IReadOnlyList<AttendanceWeek> Weeks)
{
    public int Held => Weeks.Sum(w => w.Held);
    public double Present => Math.Round(Weeks.Sum(w => w.Present), 2);
    public double Absent => Math.Round(Math.Max(0, Held - Present), 2);
    public int LateCount => Weeks.Sum(w => w.LateCount);
    public int FullAbsentCount => Weeks.Count(w => w.Held > 0 && w.Present <= 0.001);
    public int LatestWeek => Weeks.LastOrDefault()?.Week ?? 0;

    public static string FormatNum(double v) =>
        Math.Abs(v - Math.Round(v)) < 1e-6 ? ((int)Math.Round(v)).ToString() : v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    public string Summary => Held == 0
        ? "Chưa có buổi đã điểm danh"
        : LateCount > 0
            ? $"Có mặt {FormatNum(Present)}/{Held} buổi · mất {FormatNum(Absent)} buổi (đi muộn {LateCount} buổi [-0.5], vắng {FullAbsentCount} buổi)"
            : $"Có mặt {FormatNum(Present)}/{Held} buổi · vắng {FormatNum(Absent)} buổi";

    public string Warnings
    {
        get
        {
            var messages = new List<string>();
            var previous = 0;
            foreach (var entry in Weeks)
            {
                if (entry.Held > 0 && entry.Present <= 0.001)
                {
                    if (previous > 0 && entry.Week == previous + 1)
                        messages.Add($"Vắng liên tiếp buổi {previous} và buổi {entry.Week}");
                    previous = entry.Week;
                }
                else previous = 0;
            }
            if (Absent >= 2.0)
                messages.Add($"Đã mất {FormatNum(Absent)}/{Held} buổi học (vượt ngưỡng 20% — nguy cơ cấm thi)");
            else if (Absent >= 1.0 && LateCount > 0)
                messages.Add($"Đi muộn {LateCount} buổi (-{FormatNum(LateCount * 0.5)} buổi) · tổng mất {FormatNum(Absent)}/{Held} buổi");
            return string.Join(". ", messages);
        }
    }
}

public sealed class WeeklyAttendanceStore
{
    private readonly IDbContextFactory<ApplicationDbContext> _dbFactory;
    private readonly object gate = new();
    private readonly string term;
    private List<AttendanceSessionEntity>? sessionsCache;

    public WeeklyAttendanceStore(IDbContextFactory<ApplicationDbContext> dbFactory, IConfiguration configuration)
    {
        _dbFactory = dbFactory;
        term = configuration["Attendance:Term"] ?? "current";
    }

    private List<AttendanceSessionEntity> LoadSessionsUnsafe()
    {
        if (sessionsCache != null) return sessionsCache;
        using var db = _dbFactory.CreateDbContext();
        sessionsCache = db.AttendanceSessions
            .AsNoTracking()
            .Include(s => s.Records)
            .Where(s => s.Term == term)
            .OrderBy(s => s.Week)
            .ThenBy(s => s.SessionNumber)
            .ToList();
        return sessionsCache;
    }

    private static AttendanceProgress BuildProgress(int studentId, List<AttendanceSessionEntity> sessions)
    {
        var weeks = sessions
            .SelectMany(s => s.Records
                .Where(r => r.StudentId == studentId)
                .Select(r => new AttendanceWeek(s.Week, 1, r.Credit, r.IsLate || Math.Abs(r.Credit - 0.5) < 0.01 ? 1 : 0)))
            .GroupBy(w => w.Week)
            .OrderBy(g => g.Key)
            .Select(g => new AttendanceWeek(g.Key, g.Sum(w => w.Held), Math.Round(g.Sum(w => w.Present), 2), g.Sum(w => w.LateCount)))
            .ToArray();
        return new AttendanceProgress(weeks);
    }

    public AttendanceProgress Read(int id)
    {
        lock (gate) return BuildProgress(id, LoadSessionsUnsafe());
    }

    public void Import(string className, int week, int number, int[] roster, int[] present)
    {
        var credits = roster.ToDictionary(id => id, id => present.Contains(id) ? 1.0 : 0.0);
        Import(className, week, number, roster, credits);
    }

    public void Import(string className, int week, int number, int[] roster, Dictionary<int, double> credits)
    {
        var normClass = UserAccountStore.NormalizeClassName(className);
        lock (gate)
        {
            var sessions = LoadSessionsUnsafe();
            if (sessions.Any(s => string.Equals(s.ClassName, normClass, StringComparison.OrdinalIgnoreCase) && s.Week == week && s.SessionNumber == number))
                throw new InvalidDataException("Lớp đã điểm danh buổi này. Số buổi có mặt đã được giữ nguyên.");

            if (sessions.Count(s => string.Equals(s.ClassName, normClass, StringComparison.OrdinalIgnoreCase)) >= 9 ||
                roster.Any(id => BuildProgress(id, sessions).Held >= 9))
                throw new InvalidDataException("Học phần đã đủ 9 buổi.");

            var entity = new AttendanceSessionEntity
            {
                Term = term,
                ClassName = normClass,
                Week = week,
                SessionNumber = number,
                CreatedAt = DateTime.Now
            };

            foreach (var sid in roster.Distinct())
            {
                var credit = credits.TryGetValue(sid, out var v) ? Math.Clamp(Math.Round(v, 2), 0.0, 1.0) : 0.0;
                entity.Records.Add(new AttendanceRecordEntity
                {
                    StudentId = sid,
                    Credit = credit,
                    IsLate = Math.Abs(credit - 0.5) < 0.01
                });
            }

            using var db = _dbFactory.CreateDbContext();
            db.AttendanceSessions.Add(entity);
            db.SaveChanges();
            sessions.Add(entity);
        }
    }
}
