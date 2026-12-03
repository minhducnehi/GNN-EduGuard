using GNN_EduGuard.Data;
using GNN_EduGuard.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace GNN_EduGuard.Services;

public record AssignmentMark(
    string Term,
    string ClassName,
    int Week,
    int Session,
    string Assignment,
    int StudentId,
    decimal Score,
    bool Submitted = true,
    bool IsLate = false)
{
    public bool IsLow => Score < 5m;
}

public sealed class AssignmentGradeStore
{
    private readonly IDbContextFactory<ApplicationDbContext> _dbFactory;
    private readonly string term;
    private readonly object gate = new();
    private List<AssignmentMark>? cache;

    public AssignmentGradeStore(IDbContextFactory<ApplicationDbContext> dbFactory, IConfiguration configuration)
    {
        _dbFactory = dbFactory;
        term = configuration["Attendance:Term"] ?? "current";
    }

    private List<AssignmentMark> LoadUnsafe()
    {
        if (cache != null) return cache;
        using var db = _dbFactory.CreateDbContext();
        cache = db.Grades
            .AsNoTracking()
            .Include(g => g.Assignment)
            .Where(g => g.Assignment != null && g.Assignment.Term == term)
            .OrderBy(g => g.Assignment!.Week)
            .ThenBy(g => g.Assignment!.SessionNumber)
            .ThenBy(g => g.Assignment!.Title)
            .Select(g => new AssignmentMark(
                g.Assignment!.Term,
                g.Assignment.ClassName,
                g.Assignment.Week,
                g.Assignment.SessionNumber,
                g.Assignment.Title,
                g.StudentId,
                g.Score,
                g.Submitted,
                g.IsLate))
            .ToList();
        return cache;
    }

    public List<AssignmentMark> Read(int studentId)
    {
        lock (gate) return LoadUnsafe().Where(m => m.StudentId == studentId)
            .OrderBy(m => m.Week).ThenBy(m => m.Session).ThenBy(m => m.Assignment).ToList();
    }

    public decimal? ExactAverage(int studentId)
    {
        var marks = Read(studentId);
        return marks.Count == 0 ? null : Math.Round(marks.Average(m => m.Score), 2, MidpointRounding.AwayFromZero);
    }

    public int RoundedAverage(int studentId, int fallback)
    {
        var marks = Read(studentId);
        return marks.Count == 0 ? fallback : (int)Math.Round(marks.Average(m => m.Score), MidpointRounding.AwayFromZero);
    }

    public double ReadLateRate(int studentId)
    {
        var marks = Read(studentId);
        var submitted = marks.Where(m => m.Submitted).ToList();
        if (submitted.Count == 0) return 0.0;
        return Math.Round((double)submitted.Count(m => m.IsLate) / submitted.Count, 3);
    }

    public (int Completed, int Total) ReadCompletion(int studentId, string className, int fallbackCompleted, int fallbackTotal)
    {
        lock (gate)
        {
            var all = LoadUnsafe().Where(m => string.Equals(m.ClassName, className, StringComparison.OrdinalIgnoreCase)).ToList();
            var classTotal = all
                .Select(m => (m.Session, Name: m.Assignment.Trim().ToLowerInvariant()))
                .Distinct()
                .Count();
            if (classTotal == 0)
            {
                var safeTotal = Math.Max(0, fallbackTotal);
                return (Math.Clamp(fallbackCompleted, 0, safeTotal), safeTotal);
            }

            var completed = all
                .Where(m => m.StudentId == studentId && m.Submitted)
                .Select(m => (m.Session, Name: m.Assignment.Trim().ToLowerInvariant()))
                .Distinct()
                .Count();
            return (Math.Clamp(completed, 0, classTotal), classTotal);
        }
    }

    public void Import(string className, int week, int session, string assignment, Dictionary<int, decimal> scores)
    {
        var entries = scores.ToDictionary(kv => kv.Key, kv => new GradeImportItem(kv.Value, Submitted: true, IsLate: false));
        ImportDetailed(className, week, session, assignment, entries);
    }

    public void ImportDetailed(string className, int week, int session, string assignment, Dictionary<int, GradeImportItem> entries)
    {
        var normClass = UserAccountStore.NormalizeClassName(className);
        var cleanAssign = assignment.Trim();
        var cleanAssignLower = cleanAssign.ToLower();

        lock (gate)
        {
            var studentIds = entries.Keys.ToList();
            using var db = _dbFactory.CreateDbContext();

            var assignmentEntity = db.Assignments.FirstOrDefault(a =>
                a.Term == term &&
                a.ClassName == normClass &&
                a.Week == week &&
                a.SessionNumber == session &&
                a.Title.ToLower() == cleanAssignLower);

            if (assignmentEntity == null)
            {
                assignmentEntity = new AssignmentEntity
                {
                    Term = term,
                    ClassName = normClass,
                    Week = week,
                    SessionNumber = session,
                    Title = cleanAssign,
                    CreatedAt = DateTime.Now
                };
                db.Assignments.Add(assignmentEntity);
                db.SaveChanges();
            }

            var existingGrades = db.Grades
                .Where(g => g.AssignmentId == assignmentEntity.Id && studentIds.Contains(g.StudentId))
                .ToList();

            if (existingGrades.Count > 0)
            {
                db.Grades.RemoveRange(existingGrades);
            }

            var newEntities = entries.Select(kv => new StudentGradeEntity
            {
                AssignmentId = assignmentEntity.Id,
                StudentId = kv.Key,
                Score = Math.Clamp(kv.Value.Score, 0m, 10m),
                Submitted = kv.Value.Submitted,
                IsLate = kv.Value.IsLate,
                UpdatedAt = DateTime.Now
            }).ToList();

            db.Grades.AddRange(newEntities);
            db.SaveChanges();

            var marks = LoadUnsafe();
            marks.RemoveAll(m =>
                string.Equals(m.ClassName, normClass, StringComparison.OrdinalIgnoreCase) &&
                m.Week == week &&
                m.Session == session &&
                string.Equals(m.Assignment, cleanAssign, StringComparison.OrdinalIgnoreCase) &&
                entries.ContainsKey(m.StudentId));

            marks.AddRange(entries.Select(s => new AssignmentMark(
                term,
                normClass,
                week,
                session,
                assignmentEntity.Title,
                s.Key,
                Math.Clamp(s.Value.Score, 0m, 10m),
                s.Value.Submitted,
                s.Value.IsLate)));
        }
    }
}

public record GradeImportItem(decimal Score, bool Submitted = true, bool IsLate = false);
