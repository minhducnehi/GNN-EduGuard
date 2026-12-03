using GNN_EduGuard.Models;

namespace GNN_EduGuard.Services;

public record RosterEntry(
    string StudentCode,
    string FullName,
    string ClassName,
    string Email,
    double? PreviousGpa,
    int Id = 0,
    double? LatestSemesterGpa = null)
{
    public Student ToStudent()
    {
        var cumGpa = PreviousGpa;
        var latGpa = LatestSemesterGpa ?? PreviousGpa;
        return new()
        {
            Id = Id,
            StudentCode = StudentCode,
            FullName = FullName,
            ClassName = ClassName,
            Email = Email,
            GpaBefore = cumGpa ?? 0,
            HasPreviousGpa = cumGpa.HasValue,
            LatestSemesterGpa = latGpa ?? 0,
            HasLatestSemesterGpa = latGpa.HasValue,
            IsImported = true,
            HasBeenEvaluated = false,
            HasAssignmentGrade = false,
            TotalSessions = 0,
            AttendedSessions = 0,
            LateSessions = 0,
            CompletedAssignments = 0,
            TotalAssignments = 0,
            TopRiskFactor = "Chưa có buổi học được điểm danh"
        };
    }
}
