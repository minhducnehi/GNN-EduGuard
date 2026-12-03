using System.Security.Cryptography;
using System.Text;
using GNN_EduGuard.Data;
using GNN_EduGuard.Models;
using Microsoft.EntityFrameworkCore;

namespace GNN_EduGuard.Services;

public sealed class InterventionStore
{
    private readonly IDbContextFactory<ApplicationDbContext> _dbFactory;
    private readonly object gate = new();
    private List<InterventionLog>? cache;

    public InterventionStore(IDbContextFactory<ApplicationDbContext> dbFactory)
    {
        _dbFactory = dbFactory;
    }

    private List<InterventionLog> LoadUnsafe()
    {
        if (cache != null) return cache;
        using var db = _dbFactory.CreateDbContext();
        cache = db.InterventionLogs.AsNoTracking().OrderBy(l => l.Id).ToList();
        return cache;
    }

    public List<InterventionLog> Read(int studentId)
    {
        lock (gate) return LoadUnsafe().Where(l => l.StudentId == studentId).OrderByDescending(l => l.Id).ToList();
    }

    public List<InterventionLog> ReadAll()
    {
        lock (gate) return LoadUnsafe().OrderByDescending(l => l.CreatedAt).ToList();
    }

    public ILookup<int, InterventionStatus> StatusByStudent()
    {
        lock (gate) return LoadUnsafe().ToLookup(l => l.StudentId, l => l.Status);
    }

    public InterventionLog? Find(int id)
    {
        lock (gate) return LoadUnsafe().Find(l => l.Id == id);
    }

    public static bool IsDeliveredWarning(InterventionLog log) =>
        string.Equals(log.AdvisorRole, "System", StringComparison.OrdinalIgnoreCase) ||
        log.ActionType.Contains("Email", StringComparison.OrdinalIgnoreCase) ||
        log.AdvisorNotes.StartsWith("Đã gửi cảnh báo học vụ qua email.", StringComparison.Ordinal);

    public (int TotalLogs, int IntervenedStudents, int ImprovedStudents, double AvgReductionPct) ComputeClosedLoopStats(
        IReadOnlyCollection<Student> scopedStudents)
    {
        if (scopedStudents.Count == 0) return (0, 0, 0, 0.0);
        var byId = scopedStudents.ToDictionary(s => s.Id);

        lock (gate)
        {
            var scopedLogs = LoadUnsafe().Where(l => byId.ContainsKey(l.StudentId)).ToList();
            if (scopedLogs.Count == 0) return (0, 0, 0, 0.0);

            int intervened = 0;
            int improved = 0;
            var reductions = new List<double>();

            foreach (var grp in scopedLogs.GroupBy(l => l.StudentId))
            {
                intervened++;
                var student = byId[grp.Key];
                var baselineLog = grp.OrderBy(l => l.CreatedAt).FirstOrDefault(l => l.WarningBaseline.HasValue);
                if (baselineLog?.WarningBaseline is not double baseRisk) continue;

                double currentRisk = grp.OrderByDescending(l => l.Id).FirstOrDefault(l => l.RiskAfter.HasValue)?.RiskAfter
                                     ?? student.RiskProbability;
                double delta = currentRisk - baseRisk; // negative means risk decreased!
                if (delta <= -0.01)
                {
                    improved++;
                    reductions.Add(Math.Abs(delta) * 100.0);
                }
            }

            double avgRed = reductions.Count > 0 ? Math.Round(reductions.Average(), 1) : 0.0;
            return (scopedLogs.Count, intervened, improved, avgRed);
        }
    }

    public InterventionLog? ReviewWarning(Student student, DateTime now)
    {
        lock (gate)
        {
            var logs = LoadUnsafe();
            var warning = logs.LastOrDefault(l => l.StudentId == student.Id && IsDeliveredWarning(l));
            if (warning == null || warning.ReviewedAt.HasValue) return warning;
            if (now < warning.CreatedAt.AddDays(7)) return warning;

            var noResponse = warning.StudentRespondedAt == null && warning.Status == InterventionStatus.PendingResponse;
            var noImprovement = student.RiskProbability >= warning.WarningBaseline;
            var reasons = new List<string>();
            if (noImprovement) reasons.Add("xác suất nguy cơ chưa giảm");
            if (noResponse) reasons.Add("chưa nhận được cam kết trong hồ sơ");

            warning.FollowUpLevel = reasons.Count > 0 ? RiskLevel.HighRisk : RiskLevel.Safe;
            warning.ReviewedAt = now;
            warning.RiskAfter = student.RiskProbability;
            if (warning.WarningBaseline.HasValue)
            {
                warning.RiskDelta = Math.Round(student.RiskProbability - warning.WarningBaseline.Value, 4);
            }
            warning.ReviewNote = reasons.Count > 0
                ? $"Ưu tiên theo dõi mức cao vì {string.Join(" và ", reasons)}."
                : "Đã ghi nhận phản hồi. Tiếp tục theo dõi theo đánh giá học tập hiện tại.";

            using var db = _dbFactory.CreateDbContext();
            db.InterventionLogs.Update(warning);
            db.SaveChanges();
            return warning;
        }
    }

    public void Add(InterventionLog log)
    {
        lock (gate)
        {
            var logs = LoadUnsafe();
            log.Id = 0; // Let PostgreSQL SERIAL assign authoritative ID
            using var db = _dbFactory.CreateDbContext();
            db.InterventionLogs.Add(log);
            db.SaveChanges();
            logs.Add(log);
        }
    }

    public void UpdateOutcomeSnapshot(int studentId, double currentRisk)
    {
        lock (gate)
        {
            var logs = LoadUnsafe();
            var targets = logs.Where(l => l.StudentId == studentId && l.WarningBaseline.HasValue).ToList();
            if (targets.Count == 0) return;

            bool changed = false;
            using var db = _dbFactory.CreateDbContext();
            foreach (var log in targets)
            {
                var newAfter = Math.Round(currentRisk, 4);
                var newDelta = Math.Round(newAfter - log.WarningBaseline!.Value, 4);
                if (log.RiskAfter != newAfter || log.RiskDelta != newDelta)
                {
                    log.RiskAfter = newAfter;
                    log.RiskDelta = newDelta;
                    db.InterventionLogs.Update(log);
                    changed = true;
                }
            }
            if (changed) db.SaveChanges();
        }
    }

    internal static string HashReplyCode(string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim().ToUpperInvariant())));

    public bool RespondByCode(string code, string commitment)
    {
        lock (gate)
        {
            var hash = HashReplyCode(code);
            var logs = LoadUnsafe();
            var log = logs.Find(l => l.ReplyCodeHash == hash && !l.ReviewedAt.HasValue);
            if (log == null || !RecordResponse(log, commitment)) return false;

            using var db = _dbFactory.CreateDbContext();
            db.InterventionLogs.Update(log);
            db.SaveChanges();
            return true;
        }
    }

    public bool Respond(int id, int studentId, string commitment) =>
        Update(id, studentId, log => RecordResponse(log, commitment));

    private static bool RecordResponse(InterventionLog log, string commitment)
    {
        if (log.Status == InterventionStatus.Completed) return false;
        log.StudentCommitment = commitment.Trim();
        log.StudentRespondedAt = DateTime.Now;
        log.Status = InterventionStatus.Committed;
        log.ReplyCodeHash = null;
        return true;
    }

    public bool Complete(int id, int studentId) => Update(id, studentId, log =>
    {
        if (log.Status != InterventionStatus.Committed) return false;
        log.Status = InterventionStatus.Completed;
        return true;
    });

    private bool Update(int id, int studentId, Func<InterventionLog, bool> change)
    {
        lock (gate)
        {
            var logs = LoadUnsafe();
            var log = logs.Find(l => l.Id == id && l.StudentId == studentId);
            if (log == null || !change(log)) return false;

            using var db = _dbFactory.CreateDbContext();
            db.InterventionLogs.Update(log);
            db.SaveChanges();
            return true;
        }
    }
}
