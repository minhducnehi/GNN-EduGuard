namespace GNN_EduGuard.Models
{
    public class RiskExplanation
    {
        public string FeatureName { get; set; } = string.Empty;
        public double ImpactScore { get; set; } // Tác động SHAP / Attention (+ tăng nguy cơ, - giảm nguy cơ)
        public string Description { get; set; } = string.Empty;
        public bool IsNegativeImpact { get; set; }
    }

    public class SubgraphExplanationItem
    {
        public string EdgeType { get; set; } = string.Empty;
        public string AssignmentNode { get; set; } = string.Empty;
        public string ConceptNode { get; set; } = string.Empty;
        public double RiskContribution { get; set; }
        public string Explanation { get; set; } = string.Empty;
    }

    public class WeeklyTrajectoryPoint
    {
        public int Week { get; set; }
        public double RiskScore { get; set; }
        public string Status { get; set; } = string.Empty;
    }

    public enum InterventionStatus { PendingResponse, Committed, Completed }

    public class InterventionLog
    {
        public int Id { get; set; }
        public int StudentId { get; set; }
        public string AdvisorName { get; set; } = string.Empty;
        public string AdvisorRole { get; set; } = string.Empty;
        public DateOnly? DueDate { get; set; }
        public string? StudentCommitment { get; set; }
        public DateTime? StudentRespondedAt { get; set; }
        [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<InterventionStatus>))]
        public InterventionStatus Status { get; set; }
        public string ActionType { get; set; } = "Tư vấn 1-1";
        public string AdvisorNotes { get; set; } = string.Empty;
        public string? WarningContent { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public double? WarningBaseline { get; set; }
        public double? RiskAfter { get; set; }
        public double? RiskDelta { get; set; }
        public string? ReplyCodeHash { get; set; }
        public RiskLevel FollowUpLevel { get; set; }
        public DateTime? ReviewedAt { get; set; }
        public string? ReviewNote { get; set; }
    }

    public record AssignmentIssue(int Week, string Reason);

    public class EgoGraphNodeDto
    {
        public string Id { get; set; } = string.Empty;
        public string NodeType { get; set; } = string.Empty; // student | course | attendance | gpa | assignment | concept | peer
        public string Label { get; set; } = string.Empty;
        public int Ring { get; set; }
        public string Status { get; set; } = "neutral"; // safe | warning | danger | neutral
        public string Subtitle { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public double? Score { get; set; }
    }

    public class EgoGraphEdgeDto
    {
        public string Id { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string Relation { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string Status { get; set; } = "neutral";
        public double Weight { get; set; } = 0.25;
        public string Explanation { get; set; } = string.Empty;
    }

    public class EgoGraphSummaryDto
    {
        public int TotalNodes { get; set; }
        public int TotalEdges { get; set; }
        public int RiskEdges { get; set; }
        public bool IncludesPeers { get; set; }
    }

    public class EgoGraphDto
    {
        public string CenterNodeId { get; set; } = string.Empty;
        public List<EgoGraphNodeDto> Nodes { get; set; } = new();
        public List<EgoGraphEdgeDto> Edges { get; set; } = new();
        public EgoGraphSummaryDto Summary { get; set; } = new();
    }

    public class RiskPredictionDetail
    {
        public Student Student { get; set; } = null!;
        public List<AssignmentIssue>? AssignmentIssues { get; set; }
        public List<RiskExplanation> Explanations { get; set; } = new();
        public List<SubgraphExplanationItem> SubgraphExplanations { get; set; } = new();
        public List<WeeklyTrajectoryPoint> EarlyWarningTrajectory { get; set; } = new();
        public string RiskScoreKind { get; set; } = "composite_warning_score_not_calibrated_probability";
        public string ModelValidationStatus { get; set; } = "unvalidated";
        public string TrajectoryKind { get; set; } = "unavailable";
        public List<string> WeakConcepts { get; set; } = new();
        public List<string> RecommendedActions { get; set; } = new();
        public List<InterventionLog> InterventionHistory { get; set; } = new();
        public EgoGraphDto? EgoGraph { get; set; }
    }
}
