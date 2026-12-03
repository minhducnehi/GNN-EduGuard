using System.Net.Http.Json;
using System.Text.Json;
using GNN_EduGuard.Models;
using GNN_EduGuard.Models.ViewModels;

namespace GNN_EduGuard.Services
{
    public class GnnAiClientService : IStudentService
    {
        private readonly HttpClient _httpClient;
        private readonly WeeklyAttendanceStore _attendance;
        private readonly AssignmentGradeStore _grades;
        private readonly MockStudentService _fallbackService;
        private readonly ILogger<GnnAiClientService> _logger;
        private readonly WarningMonitor _monitor;
        private readonly InterventionStore _interventions;

        public GnnAiClientService(
            HttpClient httpClient,
            IConfiguration configuration,
            ILogger<GnnAiClientService> logger,
            WeeklyAttendanceStore attendance,
            AssignmentGradeStore grades,
            MockStudentService students,
            WarningMonitor monitor,
            InterventionStore interventions)
        {
            _httpClient = httpClient;
            _attendance = attendance;
            _grades = grades;
            _monitor = monitor;
            _interventions = interventions;
            var baseUrl = Environment.GetEnvironmentVariable("AI_SERVICE_URL")
                          ?? configuration["AiService:BaseUrl"]
                          ?? "http://127.0.0.1:8000";
            _httpClient.BaseAddress = new Uri(baseUrl);
            _httpClient.Timeout = TimeSpan.FromSeconds(30);
            _fallbackService = students;
            _logger = logger;
        }

        private static JsonElement _cachedBenchmark;
        private static JsonElement _cachedFeatureImportance;
        private static DateTime _dashboardMetaCachedUntil = DateTime.MinValue;

        public async Task<DashboardViewModel> GetDashboardDataAsync()
        {
            var dashboard = await _fallbackService.GetDashboardDataAsync();
            var now = DateTime.UtcNow;

            if (now < _dashboardMetaCachedUntil &&
                _cachedFeatureImportance.ValueKind == JsonValueKind.Object &&
                _cachedBenchmark.ValueKind == JsonValueKind.Object)
            {
                ApplyFeatureImportanceJson(dashboard, _cachedFeatureImportance);
                ApplyBenchmarkJson(dashboard, _cachedBenchmark);
                return dashboard;
            }

            var fiTask = FetchFeatureImportanceAsync();
            var benchTask = FetchBenchmarkAsync();
            await Task.WhenAll(fiTask, benchTask);

            var fi = await fiTask;
            var bench = await benchTask;
            if (fi.ValueKind == JsonValueKind.Object) _cachedFeatureImportance = fi;
            if (bench.ValueKind == JsonValueKind.Object) _cachedBenchmark = bench;
            if (fi.ValueKind == JsonValueKind.Object && bench.ValueKind == JsonValueKind.Object)
            {
                _dashboardMetaCachedUntil = now.AddMinutes(5);
            }

            ApplyFeatureImportanceJson(dashboard, fi);
            if (bench.ValueKind == JsonValueKind.Object)
            {
                ApplyBenchmarkJson(dashboard, bench);
            }

            return dashboard;
        }

        private async Task<JsonElement> FetchBenchmarkAsync()
        {
            try
            {
                var bench = await _httpClient.GetFromJsonAsync<JsonElement>("/api/models/benchmark");
                if (bench.ValueKind == JsonValueKind.Object) return bench;
            }
            catch
            {
                try
                {
                    var localPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "ai-service", "gnn", "data", "processed", "benchmark_summary.json"));
                    if (File.Exists(localPath))
                    {
                        var rawJson = await File.ReadAllTextAsync(localPath);
                        return JsonSerializer.Deserialize<JsonElement>(rawJson);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug("Could not load local benchmark_summary.json: {Message}", ex.Message);
                }
            }
            return default;
        }

        private async Task<JsonElement> FetchFeatureImportanceAsync()
        {
            try
            {
                var fi = await _httpClient.GetFromJsonAsync<JsonElement>("/api/models/feature-importance");
                if (fi.ValueKind == JsonValueKind.Object) return fi;
            }
            catch
            {
                try
                {
                    var localPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "ai-service", "gnn", "data", "processed", "feature_importance.json"));
                    if (File.Exists(localPath))
                    {
                        return JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(localPath));
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug("Could not load local feature_importance.json: {Message}", ex.Message);
                }
            }
            return default;
        }

        internal static void ApplyFeatureImportanceJson(DashboardViewModel dashboard, JsonElement fi)
        {
            if (fi.ValueKind != JsonValueKind.Object) return;
            if (fi.TryGetProperty("model", out var modelProp) && modelProp.ValueKind == JsonValueKind.String)
            {
                var modelStr = modelProp.GetString();
                if (!string.IsNullOrWhiteSpace(modelStr))
                {
                    dashboard.FeatureImportanceModelName = modelStr;
                }
            }
            if (fi.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String)
            {
                dashboard.FeatureImportanceMethod = method.GetString() ?? string.Empty;
            }
            if (!fi.TryGetProperty("features", out var feats) || feats.ValueKind != JsonValueKind.Array) return;

            var items = new List<FeatureImportanceItem>();
            foreach (var item in feats.EnumerateArray())
            {
                var key = item.TryGetProperty("feature_key", out var k) ? k.GetString() ?? "" : "";
                var name = item.TryGetProperty("feature_name", out var n) ? n.GetString() ?? "" : "";
                if (key is "total_clicks_norm" or "active_days_norm" ||
                    name.Contains("VLE", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (key == "submission_rate")
                {
                    name = "Số lượng bài kiểm tra & bài tập LMS đã làm";
                }

                double permAuc = item.TryGetProperty("permutation_importance", out var p) && p.ValueKind == JsonValueKind.Number
                    ? p.GetDouble()
                    : 0.0;
                double gnnIg = item.TryGetProperty("gnn_ig_importance", out var ig) && ig.ValueKind == JsonValueKind.Number
                    ? ig.GetDouble()
                    : (item.TryGetProperty("rf_impurity_importance", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetDouble() : permAuc);
                double permShift = item.TryGetProperty("gnn_permutation_shift", out var ps) && ps.ValueKind == JsonValueKind.Number
                    ? ps.GetDouble()
                    : permAuc;

                items.Add(new FeatureImportanceItem
                {
                    FeatureKey = key,
                    FeatureName = name,
                    GnnIgImportance = gnnIg,
                    GnnPermutationShift = permShift,
                    PermutationImportance = permAuc
                });
            }

            dashboard.FeatureImportances = items
                .OrderByDescending(x => x.GnnIgImportance)
                .ThenByDescending(x => x.GnnPermutationShift)
                .ToList();
        }

        internal static void ApplyBenchmarkJson(DashboardViewModel dashboard, JsonElement bench)
        {
            static ModelMetricSet? Read(JsonElement source, string key, string name)
            {
                if (!source.TryGetProperty(key, out var item) || item.ValueKind != JsonValueKind.Object)
                    return null;
                double? Metric(string field) => item.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number &&
                    value.TryGetDouble(out var number) && double.IsFinite(number) && number is >= 0 and <= 1 ? number : null;
                var f1 = Metric("f1_macro");
                var auc = Metric("auc_roc");
                var recall = Metric("recall_risk");
                return f1.HasValue && auc.HasValue && recall.HasValue
                    ? new ModelMetricSet { ModelName = name, F1Macro = f1.Value, AucRoc = auc.Value, RecallRisk = recall.Value }
                    : null;
            }

            var baseline = Read(bench, "Random Forest", "Baseline (Random Forest / Tabular)");
            var hgt = Read(bench, "HGT (HeteroGNN)", "HGT: recorded experiment");
            dashboard.HasBenchmarkMetrics = baseline != null && hgt != null;
            if (baseline != null) dashboard.BaselineMetrics = baseline;
            if (hgt != null) dashboard.GnnMetrics = hgt;
            dashboard.HasCalibrationMetrics = false;
            if (hgt != null && bench.TryGetProperty("HGT (HeteroGNN)", out var model) &&
                model.TryGetProperty("ece", out var ece) && ece.ValueKind == JsonValueKind.Number && ece.TryGetDouble(out var error) && error is >= 0 and <= 1 &&
                model.TryGetProperty("temperature", out var temperature) && temperature.ValueKind == JsonValueKind.Number && temperature.TryGetDouble(out var scale) &&
                double.IsFinite(scale) && scale > 0)
            {
                dashboard.CalibrationEce = error;
                dashboard.OptimalTemperature = scale;
                dashboard.HasCalibrationMetrics = true;
            }
        }

        public Task<List<Student>> GetAllStudentsAsync(string? search = null, RiskLevel? riskFilter = null) =>
            _fallbackService.GetAllStudentsAsync(search, riskFilter);

        public Task<Student?> GetStudentByIdAsync(int id) =>
            _fallbackService.GetStudentByIdAsync(id);

        public async Task<RiskPredictionDetail?> GetStudentRiskDetailAsync(int id)
        {
            var gate = StudentLocks.GetOrAdd(id, _ => new SemaphoreSlim(1));
            await gate.WaitAsync();
            try { return await EvaluateAsync(id, forceEvaluate: false, includeTrajectory: true); }
            finally { gate.Release(); }
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, SemaphoreSlim> StudentLocks = new();

        private async Task<RiskPredictionDetail?> EvaluateAsync(int id, bool forceEvaluate, bool includeTrajectory = true)
        {
            var student = await GetStudentByIdAsync(id);
            if (student == null) return null;

            _fallbackService.RefreshAcademicRecord(student);
            var weeklyProgress = _attendance.Read(id);

            // Nếu sinh viên mới chỉ nạp danh sách (chưa có bất kỳ buổi điểm danh hay đầu điểm nào và chưa bấm đánh giá) thì giữ nguyên trạng thái mới nhập
            if (!forceEvaluate && student.IsUnassessed && weeklyProgress.Held == 0 && !student.HasAssignmentGrade)
            {
                return await _fallbackService.GetStudentRiskDetailAsync(id);
            }

            var fallback = await _fallbackService.GetStudentRiskDetailAsync(id);
            if (fallback == null) return null;

            bool hasPrediction = false;
            JsonElement? pyEgoGraph = null;
            try
            {
                int heldSessions = weeklyProgress.Held > 0 ? weeklyProgress.Held : Math.Max(1, student.TotalSessions);
                double attendedSessions = weeklyProgress.Held > 0 ? weeklyProgress.Present : student.AttendedSessions;

                var payload = new
                {
                    attended_sessions = Math.Clamp(attendedSessions, 0, heldSessions),
                    total_sessions = Math.Clamp(heldSessions, 1, 9),
                    assignment_average_score = student.HasAssignmentGrade ? (double?)student.AssignmentAverageScore : null,
                    submission_rate = student.TotalAssignments > 0 ? (double?)student.SubmissionRate : null,
                    late_submission_rate = student.HasAssignmentGrade ? (double?)student.LateSubmissionRate : null,
                    gpa_cumulative = student.HasPreviousGpa ? (double?)student.GpaBefore : null,
                    gpa_latest = student.HasLatestSemesterGpa
                        ? (double?)student.LatestSemesterGpa
                        : (student.HasPreviousGpa ? (double?)student.GpaBefore : null),
                    weeks = includeTrajectory
                        ? weeklyProgress.Weeks.Select(w => new { week = w.Week, held = w.Held, present = w.Present }).ToArray()
                        : null,
                    allow_dynamic_node = true,
                    fast_bulk = !includeTrajectory
                };

                using var resp = await _httpClient.PostAsJsonAsync($"/api/predict/attendance/{id}", payload);
                if (resp.IsSuccessStatusCode)
                {
                    var response = await resp.Content.ReadFromJsonAsync<JsonElement>();
                    PopulateDetailFromGnnResponse(id, fallback, response);
                    if (response.ValueKind == JsonValueKind.Object &&
                        response.TryGetProperty("ego_graph", out var egProp) &&
                        egProp.ValueKind == JsonValueKind.Object)
                    {
                        pyEgoGraph = egProp;
                    }
                    hasPrediction = response.ValueKind == JsonValueKind.Object &&
                        response.TryGetProperty("risk_score", out var score) && score.TryGetDouble(out var probability) &&
                        probability is >= 0 and <= 1;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("FastAPI AI Service offline or timed out, using live heuristic fallback: {Message}", ex.Message);
            }

            if (includeTrajectory && !student.IsUnassessed)
            {
                if (fallback.EarlyWarningTrajectory.Count == 0 && weeklyProgress.Weeks.Any(w => w.Held > 0))
                {
                    PopulateFallbackTrajectory(fallback, weeklyProgress);
                }
                var allStudents = await _fallbackService.GetAllStudentsAsync();
                var classPeers = allStudents.Where(s => string.Equals(s.ClassName, student.ClassName, StringComparison.OrdinalIgnoreCase)).ToList();
                fallback.EgoGraph = EgoGraphBuilder.Build(
                    fallback,
                    weeklyProgress,
                    _grades.Read(id),
                    classPeers,
                    pyEgoGraph,
                    includePeers: true);
            }

            // Kiểm tra cảnh báo sớm ngay sau mỗi buổi học / đầu điểm (kể cả dùng GNN hoặc fallback)
            if (hasPrediction || !student.IsUnassessed)
            {
                await _monitor.CheckAsync(student);
                fallback.InterventionHistory = _fallbackService.EnrichLogs(student, _interventions.Read(id));
            }
            else
            {
                fallback.InterventionHistory = _fallbackService.EnrichLogs(student, fallback.InterventionHistory);
            }

            return fallback;
        }

        private void PopulateDetailFromGnnResponse(int id, RiskPredictionDetail fallback, JsonElement response)
        {
            if (response.ValueKind == JsonValueKind.Undefined) return;

            double newProb = fallback.Student.RiskProbability;
            if (response.TryGetProperty("risk_score", out var scoreProp))
            {
                newProb = scoreProp.GetDouble();
                fallback.Student.RiskProbability = newProb;
                fallback.Student.RiskLevel = MockStudentService.ClassifyRisk(newProb);
            }

            string? topReason = null;
            if (response.TryGetProperty("reasons", out var reasonsProp) && reasonsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in reasonsProp.EnumerateArray())
                {
                    var candidate = r.GetString();
                    if (!string.IsNullOrWhiteSpace(candidate) &&
                        !candidate.Contains("VLE", StringComparison.OrdinalIgnoreCase))
                    {
                        topReason = candidate;
                        break;
                    }
                }
            }

            _fallbackService.SyncStudentPrediction(id, newProb, topReason);

            // 1. Populate GNN XAI Feature Attributions
            if (response.TryGetProperty("feature_attributions", out var attrProp) && attrProp.ValueKind == JsonValueKind.Array)
            {
                fallback.Explanations.Clear();
                foreach (var item in attrProp.EnumerateArray())
                {
                    var fKey = item.TryGetProperty("feature_key", out var fk) ? fk.GetString() ?? "" : "";
                    var fName = item.TryGetProperty("feature_name", out var fn) ? fn.GetString() ?? "GNN Feature" : "GNN Feature";
                    var fDesc = item.TryGetProperty("description", out var desc) ? desc.GetString() ?? "" : "";

                    if (fKey is "total_clicks_norm" or "active_days_norm" ||
                        fName.Contains("VLE", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (fKey == "submission_rate" || fName.Contains("đúng tiến độ", StringComparison.OrdinalIgnoreCase))
                    {
                        fName = "Số lượng bài kiểm tra & bài tập LMS đã làm";
                        fDesc = $"Đã hoàn thành {fallback.Student.CompletedAssignments}/{fallback.Student.TotalAssignments} đầu bài (vắng/chưa nộp {fallback.Student.MissingAssignments} bài tính 0đ)";
                    }

                    fallback.Explanations.Add(new RiskExplanation
                    {
                        FeatureName = fName,
                        Description = fDesc,
                        ImpactScore = item.TryGetProperty("impact_score", out var imp) ? imp.GetDouble() : 0.0,
                        IsNegativeImpact = item.TryGetProperty("is_negative_impact", out var neg) && neg.GetBoolean()
                    });
                }
            }

            if (response.TryGetProperty("assignment_issues", out var issues) && issues.ValueKind == JsonValueKind.Array)
                fallback.AssignmentIssues = issues.Deserialize<List<AssignmentIssue>>(JsonSerializerOptions.Web);

            if (response.TryGetProperty("subgraph_explanations", out var subProp) && subProp.ValueKind == JsonValueKind.Array)
            {
                fallback.SubgraphExplanations.Clear();
                foreach (var item in subProp.EnumerateArray())
                {
                    fallback.SubgraphExplanations.Add(new SubgraphExplanationItem
                    {
                        EdgeType = item.TryGetProperty("edge_type", out var et) ? et.GetString() ?? "" : "",
                        AssignmentNode = item.TryGetProperty("assignment_node", out var an) ? an.GetString() ?? "" : "",
                        ConceptNode = item.TryGetProperty("concept_node", out var cn) ? cn.GetString() ?? "" : "",
                        RiskContribution = item.TryGetProperty("risk_contribution", out var rc) ? rc.GetDouble() : 0.0,
                        Explanation = item.TryGetProperty("explanation", out var ex) ? ex.GetString() ?? "" : ""
                    });
                }
            }

            if (response.TryGetProperty("early_warning_trajectory", out var trajProp) && trajProp.ValueKind == JsonValueKind.Array)
            {
                fallback.EarlyWarningTrajectory.Clear();
                foreach (var item in trajProp.EnumerateArray())
                {
                    fallback.EarlyWarningTrajectory.Add(new WeeklyTrajectoryPoint
                    {
                        Week = item.TryGetProperty("week", out var wk) ? wk.GetInt32() : 0,
                        RiskScore = item.TryGetProperty("risk_score", out var rs) ? rs.GetDouble() : 0.0,
                        Status = item.TryGetProperty("status", out var st) ? st.GetString() ?? "Low" : "Low"
                    });
                }
            }

            if (response.TryGetProperty("risk_score_kind", out var riskKind) && riskKind.ValueKind == JsonValueKind.String)
                fallback.RiskScoreKind = riskKind.GetString() ?? fallback.RiskScoreKind;
            if (response.TryGetProperty("model_validation_status", out var validation) && validation.ValueKind == JsonValueKind.String)
                fallback.ModelValidationStatus = validation.GetString() ?? fallback.ModelValidationStatus;
            if (response.TryGetProperty("trajectory_kind", out var trajectoryKind) && trajectoryKind.ValueKind == JsonValueKind.String)
                fallback.TrajectoryKind = trajectoryKind.GetString() ?? fallback.TrajectoryKind;

            if (response.TryGetProperty("weak_concepts", out var weakProp) && weakProp.ValueKind == JsonValueKind.Array)
            {
                fallback.WeakConcepts.Clear();
                foreach (var c in weakProp.EnumerateArray())
                {
                    var cName = c.GetString();
                    if (!string.IsNullOrEmpty(cName))
                    {
                        fallback.WeakConcepts.Add(cName);
                        if (fallback.Student.RiskLevel != RiskLevel.Safe)
                        {
                            fallback.RecommendedActions.Insert(0, $"Ôn tập củng cố khái niệm: {cName} (phát hiện từ kết quả kiểm tra/LMS & buổi vắng)");
                        }
                    }
                }
            }
        }

        private static void PopulateFallbackTrajectory(RiskPredictionDetail detail, AttendanceProgress progress)
        {
            var recorded = progress.Weeks
                .Where(w => w.Held > 0 && w.Week >= 1 && w.Week <= 9)
                .OrderBy(w => w.Week)
                .ToList();
            if (recorded.Count == 0) return;

            var sv = detail.Student;
            double scoreRisk = sv.HasAssignmentGrade ? Math.Clamp((65.0 - sv.AssignmentAverageScore) / 100.0, -0.10, 0.35) : 0.0;
            double gpaBase = sv.HasLatestSemesterGpa ? sv.LatestSemesterGpa : (sv.HasPreviousGpa ? sv.GpaBefore : 2.6);
            double gpaRisk = Math.Clamp((2.5 - gpaBase) * 0.14, -0.10, 0.25);

            int cumHeld = 0;
            double cumPresent = 0;
            detail.EarlyWarningTrajectory.Clear();
            foreach (var w in recorded)
            {
                cumHeld += w.Held;
                cumPresent += w.Present;
                double attRate = cumHeld > 0 ? Math.Clamp(cumPresent / cumHeld, 0.0, 1.0) : 1.0;
                double missed = Math.Max(0.0, cumHeld - cumPresent);
                double banBonus = missed >= 2.0 ? 0.22 : (missed >= 1.0 ? 0.08 : 0.0);
                double prob = Math.Clamp(0.18 + (1.0 - attRate) * 0.58 + banBonus + scoreRisk + gpaRisk, 0.02, 0.99);
                detail.EarlyWarningTrajectory.Add(new WeeklyTrajectoryPoint
                {
                    Week = w.Week,
                    RiskScore = Math.Round(prob, 4),
                    Status = prob >= 0.70 ? "High" : (prob >= 0.40 ? "Medium" : "Low")
                });
            }
            detail.TrajectoryKind = "heuristic_attendance_fallback";
        }

        public async Task ReEvaluateStudentRiskAsync(int id)
        {
            var gate = StudentLocks.GetOrAdd(id, _ => new SemaphoreSlim(1));
            await gate.WaitAsync();
            try { await EvaluateAsync(id, forceEvaluate: true, includeTrajectory: false); }
            finally { gate.Release(); }
        }

        public async Task BatchReEvaluateStudentsAsync(IEnumerable<int> studentIds)
        {
            var ids = studentIds.Distinct().ToList();
            if (ids.Count == 0) return;

            var all = await _fallbackService.GetAllStudentsAsync();
            var byId = all.ToDictionary(s => s.Id);
            var targets = ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
            if (targets.Count == 0) return;

            // Refresh local attendance & assignment aggregates first
            await _fallbackService.BatchReEvaluateStudentsAsync(ids);

            var batchItems = new List<object>(targets.Count);
            foreach (var student in targets)
            {
                var weeklyProgress = _attendance.Read(student.Id);
                int held = weeklyProgress.Held > 0 ? weeklyProgress.Held : Math.Max(1, student.TotalSessions);
                double attended = weeklyProgress.Held > 0 ? weeklyProgress.Present : student.AttendedSessions;

                batchItems.Add(new
                {
                    student_id = student.Id,
                    attended_sessions = Math.Clamp(attended, 0, held),
                    total_sessions = Math.Clamp(held, 1, 9),
                    assignment_average_score = student.HasAssignmentGrade ? (double?)student.AssignmentAverageScore : null,
                    submission_rate = student.TotalAssignments > 0 ? (double?)student.SubmissionRate : null,
                    late_submission_rate = student.HasAssignmentGrade ? (double?)student.LateSubmissionRate : null,
                    gpa_cumulative = student.HasPreviousGpa ? (double?)student.GpaBefore : null,
                    gpa_latest = student.HasLatestSemesterGpa
                        ? (double?)student.LatestSemesterGpa
                        : (student.HasPreviousGpa ? (double?)student.GpaBefore : null),
                    allow_dynamic_node = true
                });
            }

            try
            {
                using var resp = await _httpClient.PostAsJsonAsync("/api/predict/batch", new { items = batchItems });
                if (resp.IsSuccessStatusCode)
                {
                    var body = await resp.Content.ReadFromJsonAsync<JsonElement>();
                    if (body.ValueKind == JsonValueKind.Object &&
                        body.TryGetProperty("results", out var resArr) &&
                        resArr.ValueKind == JsonValueKind.Array)
                    {
                        var parsed = new List<(int Id, double RiskProb, string? TopReason, double Attended, int Total)>();
                        foreach (var el in resArr.EnumerateArray())
                        {
                            int sid = el.GetProperty("student_id").GetInt32();
                            double rp = el.GetProperty("risk_score").GetDouble();
                            string? tr = el.TryGetProperty("top_reason", out var trProp) ? trProp.GetString() : null;
                            double att = el.TryGetProperty("attended_sessions", out var aProp) ? aProp.GetDouble() : 0.0;
                            int tot = el.TryGetProperty("total_sessions", out var tProp) ? tProp.GetInt32() : 9;
                            parsed.Add((sid, rp, tr, att, tot));
                        }
                        await _fallbackService.SyncBatchPredictionsAsync(parsed);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Batch AI endpoint unavailable, kept live fallback evaluations: {Message}", ex.Message);
            }

            foreach (var student in targets)
            {
                await _monitor.CheckAsync(student);
            }
        }
    }
}
