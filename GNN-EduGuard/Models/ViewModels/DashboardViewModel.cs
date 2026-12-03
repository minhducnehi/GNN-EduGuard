using GNN_EduGuard.Services;

namespace GNN_EduGuard.Models.ViewModels
{
    public class ClassOverviewItem
    {
        public string ClassName { get; set; } = string.Empty;
        public int TotalStudents { get; set; }
        public int HighRiskCount { get; set; }
        public int ModerateRiskCount { get; set; }
        public int SafeCount { get; set; }
        public int UnassessedCount { get; set; }
        public AppUserAccount[] Advisors { get; set; } = [];
    }

    public class AdvisorPermissionsViewModel
    {
        public IReadOnlyList<AppUserAccount> Advisors { get; set; } = [];
        public List<ClassOverviewItem> Classes { get; set; } = [];
    }

    public class ModelMetricSet
    {
        public string ModelName { get; set; } = string.Empty;
        public double F1Macro { get; set; }
        public double AucRoc { get; set; }
        public double RecallRisk { get; set; }
    }

    public class FeatureImportanceItem
    {
        public string FeatureKey { get; set; } = string.Empty;
        public string FeatureName { get; set; } = string.Empty;
        public double GnnIgImportance { get; set; }
        public double GnnPermutationShift { get; set; }
        public double PermutationImportance { get; set; }
    }

    public class DashboardViewModel
    {
        public List<FeatureImportanceItem> FeatureImportances { get; set; } = new();
        public string FeatureImportanceModelName { get; set; } = "GNN HGT — kết quả thí nghiệm";
        public string FeatureImportanceMethod { get; set; } = string.Empty;

        public int TotalStudents { get; set; }
        public int HighRiskCount { get; set; }
        public int ModerateRiskCount { get; set; }
        public int SafeCount { get; set; }

        public double HighRiskPercentage => TotalStudents > 0 ? Math.Round((double)HighRiskCount / TotalStudents * 100, 1) : 0;
        public double ModerateRiskPercentage => TotalStudents > 0 ? Math.Round((double)ModerateRiskCount / TotalStudents * 100, 1) : 0;
        public double SafePercentage => TotalStudents > 0 ? Math.Round((double)SafeCount / TotalStudents * 100, 1) : 0;

        // Closed-Loop Intervention Effectiveness Analytics
        public int TotalInterventionsCount { get; set; }
        public int IntervenedStudentsCount { get; set; }
        public int ImprovedAfterInterventionCount { get; set; }
        public double InterventionSuccessRate => IntervenedStudentsCount > 0
            ? Math.Round((double)ImprovedAfterInterventionCount / IntervenedStudentsCount * 100, 1)
            : 0;
        public double AvgRiskReductionPercent { get; set; }

        // Model Scale & Calibration Info
        public int TrainedDatasetStudents { get; set; }
        public double CalibrationEce { get; set; }
        public double OptimalTemperature { get; set; }
        public bool HasBenchmarkMetrics { get; set; }
        public bool HasCalibrationMetrics { get; set; }

        public List<Student> TopHighRiskStudents { get; set; } = new();
        public List<Student> RecentEvaluatedStudents { get; set; } = new();

        public ModelMetricSet BaselineMetrics { get; set; } = new()
        {
            ModelName = "Baseline (Random Forest / Tabular)",
        };

        public ModelMetricSet GnnMetrics { get; set; } = new()
        {
            ModelName = "GNN HGT — kết quả thí nghiệm"
        };
    }
}
