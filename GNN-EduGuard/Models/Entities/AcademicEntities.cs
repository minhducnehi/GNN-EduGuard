using GNN_EduGuard.Models;

namespace GNN_EduGuard.Models.Entities;

public class ClassRoomEntity
{
    public int Id { get; set; }
    public string ClassName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public class StudentProfileEntity
{
    public int Id { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string ClassName { get; set; } = string.Empty;
    public string Gender { get; set; } = string.Empty;
    public int Age { get; set; }
    public double GpaCumulative { get; set; }
    public double GpaLatest { get; set; }
    public bool HasPreviousGpa { get; set; } = true;
    public bool HasLatestGpa { get; set; } = true;
    public bool IsImported { get; set; } = true;

    public StudentRiskEntity? Risk { get; set; }

    public static StudentProfileEntity FromDomain(Student s) => new()
    {
        Id = s.Id,
        StudentCode = s.StudentCode,
        FullName = s.FullName,
        Email = s.Email,
        ClassName = s.ClassName,
        Gender = s.Gender,
        Age = s.Age,
        GpaCumulative = s.GpaBefore,
        GpaLatest = s.LatestSemesterGpa,
        HasPreviousGpa = s.HasPreviousGpa,
        HasLatestGpa = s.HasLatestSemesterGpa,
        IsImported = s.IsImported
    };

    public Student ToDomainStudent()
    {
        var r = Risk;
        return new Student
        {
            Id = Id,
            StudentCode = StudentCode,
            FullName = FullName,
            Email = Email,
            ClassName = ClassName,
            Gender = Gender,
            Age = Age,
            GpaBefore = GpaCumulative,
            LatestSemesterGpa = GpaLatest,
            HasPreviousGpa = HasPreviousGpa,
            HasLatestSemesterGpa = HasLatestGpa,
            IsImported = IsImported,
            AttendedSessions = r?.AttendedSessions ?? 0,
            TotalSessions = r?.TotalSessions ?? 0,
            LateSessions = r?.LateSessions ?? 0,
            CompletedAssignments = r?.CompletedAssignments ?? 0,
            TotalAssignments = r?.TotalAssignments ?? 0,
            HasAssignmentGrade = r?.HasAssignmentGrade ?? false,
            LateSubmissionRate = r?.LateSubmissionRate ?? 0,
            AssignmentAverageScore = r?.AssignmentAvgScore ?? 0,
            HasBeenEvaluated = r?.HasBeenEvaluated ?? false,
            RiskProbability = r?.RiskProbability ?? 0,
            PersistedModelLevel = r?.ModelRiskLevel ?? RiskLevel.Safe,
            FollowUpLevel = r?.FollowUpLevel ?? RiskLevel.Safe,
            TopRiskFactor = r?.TopRiskFactor ?? string.Empty,
            LastEvaluatedAt = r?.EvaluatedAt ?? DateTime.Now
        };
    }
}

public class StudentRiskEntity
{
    public int StudentId { get; set; }
    public double AttendedSessions { get; set; }
    public int TotalSessions { get; set; }
    public int LateSessions { get; set; }
    public int CompletedAssignments { get; set; }
    public int TotalAssignments { get; set; }
    public bool HasAssignmentGrade { get; set; }
    public double LateSubmissionRate { get; set; }
    public double AssignmentAvgScore { get; set; }
    public bool HasBeenEvaluated { get; set; }
    public double RiskProbability { get; set; }
    public RiskLevel ModelRiskLevel { get; set; }
    public RiskLevel FollowUpLevel { get; set; }
    public string TopRiskFactor { get; set; } = string.Empty;
    public DateTime EvaluatedAt { get; set; } = DateTime.Now;

    public StudentProfileEntity? Student { get; set; }

    public static StudentRiskEntity FromDomain(Student s) => new()
    {
        StudentId = s.Id,
        AttendedSessions = s.AttendedSessions,
        TotalSessions = s.TotalSessions,
        LateSessions = s.LateSessions,
        CompletedAssignments = s.CompletedAssignments,
        TotalAssignments = s.TotalAssignments,
        HasAssignmentGrade = s.HasAssignmentGrade,
        LateSubmissionRate = s.LateSubmissionRate,
        AssignmentAvgScore = s.AssignmentAverageScore,
        HasBeenEvaluated = s.HasBeenEvaluated,
        RiskProbability = s.RiskProbability,
        ModelRiskLevel = s.PersistedModelLevel,
        FollowUpLevel = s.FollowUpLevel,
        TopRiskFactor = s.TopRiskFactor,
        EvaluatedAt = s.LastEvaluatedAt
    };
}

public class UserAccountEntity
{
    public int Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Role { get; set; } = "Student"; // Admin | Advisor | Student
    public int? StudentId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public class AdvisorClassEntity
{
    public string Username { get; set; } = string.Empty;
    public string ClassName { get; set; } = string.Empty;
}

public class AttendanceSessionEntity
{
    public int Id { get; set; }
    public string Term { get; set; } = "current";
    public string ClassName { get; set; } = string.Empty;
    public int Week { get; set; }
    public int SessionNumber { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public List<AttendanceRecordEntity> Records { get; set; } = new();
}

public class AttendanceRecordEntity
{
    public int Id { get; set; }
    public int SessionId { get; set; }
    public int StudentId { get; set; }
    public double Credit { get; set; }
    public bool IsLate { get; set; }
    public AttendanceSessionEntity? Session { get; set; }
}

public class AssignmentEntity
{
    public int Id { get; set; }
    public string Term { get; set; } = "current";
    public string ClassName { get; set; } = string.Empty;
    public int Week { get; set; }
    public int SessionNumber { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public List<StudentGradeEntity> Grades { get; set; } = new();
}

public class StudentGradeEntity
{
    public int Id { get; set; }
    public int AssignmentId { get; set; }
    public int StudentId { get; set; }
    public decimal Score { get; set; }
    public bool Submitted { get; set; } = true;
    public bool IsLate { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
    public AssignmentEntity? Assignment { get; set; }
}
