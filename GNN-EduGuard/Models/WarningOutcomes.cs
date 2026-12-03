using System.Text.Json;

namespace GNN_EduGuard.Models;

public record OutcomeEstimate(double Score, double Threshold, string Evidence)
{
    public bool Flagged => Score >= Threshold;
}

public record WarningOutcomes(OutcomeEstimate Dropout, OutcomeEstimate CourseFailure, string Inputs)
{
    public const string Missing = "Chưa đủ số liệu phân tích riêng nguy cơ nghỉ học và trượt môn.";
    public string Summary => (Dropout.Flagged, CourseFailure.Flagged) switch
    {
        (true, true) => "Nguy cơ nghỉ học & trượt môn",
        (true, false) => "Nguy cơ nghỉ học",
        (false, true) => "Nguy cơ trượt môn",
        _ => "Không có nguy cơ"
    };

    public string Description =>
        $"{Summary} (Nghỉ học: {Dropout.Score:P1} · Trượt môn: {CourseFailure.Score:P1}).";

    private record InputsModel(double AbsenceRate, double AssignmentGrade, double CumulativeGpa = 0, double LatestGpa = 0, double PreviousGpa = 0);
    private record Confusion(int Tp, int Fp);
    private record Weights(
        double Intercept,
        double AbsenceRate,
        double AssignmentGrade,
        double Threshold,
        InputsModel Center,
        Confusion TestConfusion,
        double CumulativeGpa = 0,
        double LatestGpa = 0,
        double PreviousGpa = 0)
    {
        public OutcomeEstimate Evaluate(InputsModel x)
        {
            double cumWeight = CumulativeGpa != 0 ? CumulativeGpa : PreviousGpa;
            double cumCenter = Center.CumulativeGpa != 0 ? Center.CumulativeGpa : Center.PreviousGpa;
            double latWeight = LatestGpa;
            double latCenter = Center.LatestGpa != 0 ? Center.LatestGpa : cumCenter;

            var logOdds = Intercept
                + AbsenceRate * x.AbsenceRate
                + AssignmentGrade * x.AssignmentGrade
                + cumWeight * x.CumulativeGpa
                + latWeight * x.LatestGpa;

            var factors = new[]
            {
                (Effect: AbsenceRate * (x.AbsenceRate - Center.AbsenceRate), Name: "tỷ lệ mất chuyên cần (vắng/đi muộn)"),
                (Effect: AssignmentGrade * (x.AssignmentGrade - Center.AssignmentGrade), Name: "điểm kiểm tra & bài tập"),
                (Effect: cumWeight * (x.CumulativeGpa - cumCenter), Name: "GPA trung bình các kỳ"),
                (Effect: latWeight * (x.LatestGpa - latCenter), Name: "GPA kỳ gần nhất")
            };
            var strongest = factors.MaxBy(f => f.Effect);
            var evidence = strongest.Effect > 0
                ? $"So với trung bình tập huấn luyện, {strongest.Name} làm tăng nguy cơ nhiều nhất."
                : "Không có yếu tố nào làm tăng nguy cơ so với trung bình tập huấn luyện.";
            return new(1 / (1 + Math.Exp(-logOdds)), Threshold, evidence);
        }
    }

    private static readonly Dictionary<string, Weights> Models = LoadModels();
    private static Dictionary<string, Weights> LoadModels()
    {
        using var stream = typeof(WarningOutcomes).Assembly.GetManifestResourceStream("warning_outcomes.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, Weights>>(stream, JsonSerializerOptions.Web)!;
    }

    public static WarningOutcomes? From(Student student)
    {
        if ((student.TotalSessions <= 0 && !student.HasAssignmentGrade) ||
            (student.TotalSessions > 0 && (student.AttendedSessions < 0 || student.AttendedSessions > student.TotalSessions)) ||
            !double.IsFinite(student.AssignmentAverageScore) || student.AssignmentAverageScore is < 0 or > 100 ||
            !double.IsFinite(student.GpaBefore) || student.GpaBefore is < 0 or > 4)
            return null;

        var defaultCenter = Models["y_nghi_hoc"].Center;
        double absRate = student.TotalSessions > 0
            ? student.AbsentSessions / student.TotalSessions
            : defaultCenter.AbsenceRate;
        double assGrade = student.HasAssignmentGrade
            ? student.AssignmentAverageScore / 10.0
            : defaultCenter.AssignmentGrade;
        double cumGpa = student.GpaBefore;
        double latGpa = student.HasLatestSemesterGpa ? student.LatestSemesterGpa : cumGpa;

        var x = new InputsModel(absRate, assGrade, cumGpa, latGpa, cumGpa);
        var gradeDesc = student.HasAssignmentGrade ? $"điểm KT/BT {assGrade:0.##}/10" : "chưa có đợt chấm điểm (tạm giữ mức trung tính)";
        var attDesc = student.TotalSessions > 0 ? $"mất {student.AbsentSessions:0.#}/{student.TotalSessions} buổi" : "chưa điểm danh";

        return new(
            Models["y_nghi_hoc"].Evaluate(x),
            Models["y_truot_mon"].Evaluate(x),
            $"Dữ liệu tính gồm {attDesc}, {gradeDesc}, GPA TB các kỳ {cumGpa:0.##}/4 và GPA kỳ gần nhất {latGpa:0.##}/4"
        );
    }
}
