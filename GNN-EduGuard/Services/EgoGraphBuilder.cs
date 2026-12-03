using System.Text.Json;
using GNN_EduGuard.Models;

namespace GNN_EduGuard.Services;

public static class EgoGraphBuilder
{
    private static readonly string[] ConceptCatalog =
    [
        "Con trỏ & Quản lý bộ nhớ (Pointers & Memory)",
        "Đệ quy & Quy nạp (Recursion)",
        "Cấu trúc dữ liệu tuyến tính (Stack & Queue)",
        "Cây & Đồ thị (Trees & Graphs)"
    ];

    public static EgoGraphDto Build(
        RiskPredictionDetail detail,
        AttendanceProgress progress,
        IReadOnlyList<AssignmentMark> liveMarks,
        IEnumerable<Student>? classPeers = null,
        JsonElement? pythonEgoGraph = null,
        bool includePeers = true)
    {
        var sv = detail.Student;
        var nodes = new List<EgoGraphNodeDto>();
        var edges = new List<EgoGraphEdgeDto>();
        var seenNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddNode(string id, string type, string label, int ring, string status, string subtitle, string info, double? score = null)
        {
            if (!seenNodes.Add(id)) return;
            nodes.Add(new EgoGraphNodeDto
            {
                Id = id,
                NodeType = type,
                Label = label,
                Ring = ring,
                Status = status,
                Subtitle = subtitle,
                Detail = info,
                Score = score.HasValue ? Math.Round(score.Value, 4) : null
            });
        }

        void AddEdge(string src, string dst, string rel, string label, string status, double weight, string explanation)
        {
            edges.Add(new EgoGraphEdgeDto
            {
                Id = $"{src}__{rel}__{dst}",
                Source = src,
                Target = dst,
                Relation = rel,
                Label = label,
                Status = status,
                Weight = Math.Round(Math.Clamp(weight, 0.08, 1.0), 3),
                Explanation = explanation
            });
        }

        string studentId = $"student_{sv.Id}";
        string stStatus = sv.RiskProbability >= 0.70 ? "danger" : (sv.RiskProbability >= 0.40 ? "warning" : "safe");
        AddNode(
            studentId,
            "student",
            sv.FullName,
            0,
            stStatus,
            $"{sv.StudentCode} · Nguy cơ {Math.Round(sv.RiskProbability * 100)}%",
            $"Nút trung tâm Sinh viên: {sv.FullName} ({sv.StudentCode}, Lớp {sv.ClassName}) · Xác suất nguy cơ dự báo GNN: {sv.RiskProbability:P1}.",
            sv.RiskProbability);

        // 1. Course / Class Node
        string courseId = $"course_{sv.ClassName}";
        AddNode(
            courseId,
            "course",
            $"Lớp {sv.ClassName}",
            1,
            "neutral",
            "9 buổi · 45 tiết",
            $"Lớp học phần {sv.ClassName} · Quy chế học vụ yêu cầu tối thiểu 80% chuyên cần (≥ 8/9 buổi) để dự thi cuối kỳ.");
        AddEdge(
            studentId,
            courseId,
            "enrolled",
            "đăng ký học",
            "neutral",
            0.28,
            $"Cạnh ('student', 'enrolled', 'course'): Sinh viên thuộc lớp học phần {sv.ClassName}.");

        // 2. Attendance Node (1-hop)
        int held = progress.Held > 0 ? progress.Held : sv.TotalSessions;
        double present = progress.Held > 0 ? progress.Present : sv.AttendedSessions;
        double absent = Math.Max(0, held - present);
        double attRate = held > 0 ? present / held : 1.0;
        string attStatus = held == 0 ? "neutral" : (absent >= 2.0 || attRate < 0.80 ? "danger" : (absent >= 0.5 ? "warning" : "safe"));
        string attSub = held == 0
            ? "Chưa chốt buổi học"
            : $"{Math.Round(attRate * 100)}% ({(attStatus == "danger" ? "Nguy cơ cấm thi" : (attStatus == "warning" ? "Cần lưu ý" : "Đảm bảo ≥ 80%"))})";
        string attDetail = held == 0
            ? "Chưa có buổi điểm danh nào được chốt cho học phần này."
            : $"{progress.Summary}. {(progress.Warnings.Length > 0 ? progress.Warnings : "Đủ điều kiện chuyên cần hiện tại.")}";
        AddNode(
            "attendance_reg",
            "attendance",
            held > 0 ? $"Chuyên cần {AttendanceProgress.FormatNum(present)}/{held}" : "Chuyên cần (Chưa học)",
            1,
            attStatus,
            attSub,
            attDetail,
            attRate);
        AddEdge(
            studentId,
            "attendance_reg",
            "attended_class",
            held > 0 ? $"{Math.Round(attRate * 100)}% chuyên cần" : "chưa điểm danh",
            attStatus,
            attStatus == "danger" ? 0.85 : (attStatus == "warning" ? 0.48 : 0.24),
            attDetail);

        // 3. Multi-Semester GPA Node (1-hop)
        double gpaCum = sv.HasPreviousGpa ? sv.GpaBefore : 0.0;
        double gpaLat = sv.HasLatestSemesterGpa ? sv.LatestSemesterGpa : gpaCum;
        double gpaDrop = Math.Max(0, gpaCum - gpaLat);
        string gpaStatus = !sv.HasPreviousGpa
            ? "neutral"
            : ((gpaLat < 2.0 || gpaCum < 2.0) ? "danger" : ((gpaLat < 2.4 || gpaDrop >= 0.35) ? "warning" : "safe"));
        AddNode(
            "gpa_foundation",
            "gpa",
            sv.HasPreviousGpa ? $"GPA {gpaLat:F2}/4.0" : "Chưa có GPA",
            1,
            gpaStatus,
            sv.HasPreviousGpa ? $"TB các kỳ {gpaCum:F2}/4.0" : "Tân sinh viên",
            sv.HasPreviousGpa
                ? $"Nền tảng học lực đa kỳ: GPA trung bình tích lũy {gpaCum:F2}/4.00 · Học kỳ gần nhất {gpaLat:F2}/4.00{(gpaDrop >= 0.25 ? $" (giảm {gpaDrop:F2})" : "")}."
                : "Chưa có dữ liệu GPA các học kỳ trước.",
            sv.HasPreviousGpa ? gpaLat / 4.0 : null);
        AddEdge(
            studentId,
            "gpa_foundation",
            "academic_history",
            sv.HasPreviousGpa ? $"GPA kỳ gần nhất {gpaLat:F2}" : "nền tảng GPA",
            gpaStatus,
            gpaStatus == "danger" ? 0.65 : (gpaStatus == "warning" ? 0.38 : 0.20),
            sv.HasPreviousGpa
                ? $"Đặc trưng nút GPA đưa vào HGT: TB {gpaCum:F2}/4.00, kỳ gần nhất {gpaLat:F2}/4.00."
                : "Đặc trưng GPA mặc định trung tính.");

        // 4. Assignments (1-hop) + 2-hop Concept Propagation
        var weakSet = new HashSet<string>(detail.WeakConcepts ?? [], StringComparer.OrdinalIgnoreCase);
        var linkedConceptIndices = new HashSet<int>();

        if (liveMarks.Count > 0)
        {
            var prioritized = liveMarks
                .OrderBy(m => (!m.Submitted || m.Score < 5m) ? 0 : (m.IsLate || m.Score < 6.5m ? 1 : 2))
                .ThenBy(m => m.Score)
                .Take(5)
                .ToList();

            for (int i = 0; i < prioritized.Count; i++)
            {
                var mark = prioritized[i];
                string aId = $"live_assign_{mark.Session}_{i}";
                bool isDanger = !mark.Submitted || mark.Score < 5m;
                bool isWarn = !isDanger && (mark.IsLate || mark.Score < 6.5m);
                string aStatus = isDanger ? "danger" : (isWarn ? "warning" : "safe");
                string stateText = !mark.Submitted ? "Vắng/Chưa nộp (0đ)" : (mark.IsLate ? $"{mark.Score:0.#}/10 · Nộp trễ" : $"{mark.Score:0.#}/10 · Đúng hạn");
                double weight = isDanger ? 0.72 : (isWarn ? 0.42 : 0.18);

                AddNode(
                    aId,
                    "assignment",
                    mark.Assignment.Length > 22 ? mark.Assignment[..20] + "…" : mark.Assignment,
                    1,
                    aStatus,
                    $"Buổi {mark.Session} · {stateText}",
                    $"Đầu điểm Buổi {mark.Session} — '{mark.Assignment}': {stateText}.",
                    (double)mark.Score / 10.0);

                string rel = isDanger || mark.IsLate ? "failed" : "passed";
                AddEdge(
                    studentId,
                    aId,
                    rel,
                    stateText,
                    aStatus,
                    weight,
                    $"Cạnh tương tác ('student', '{rel}', 'assignment'): {mark.Assignment} (Buổi {mark.Session}) — {stateText}.");

                int cIdx = Math.Abs(mark.Session - 1) % ConceptCatalog.Length;
                string cFull = ConceptCatalog[cIdx];
                string cShort = cFull.Split('(')[0].Trim();
                string cId = $"concept_{cIdx}";
                bool cWeak = isDanger || isWarn || weakSet.Contains(cFull);
                linkedConceptIndices.Add(cIdx);

                AddNode(
                    cId,
                    "concept",
                    cShort,
                    2,
                    isDanger ? "danger" : (cWeak ? "warning" : "safe"),
                    cWeak ? "Chủ đề cần ôn bù" : "Chủ đề nắm vững",
                    $"Nút Khái niệm kiến thức bậc 2 (Concept Node): {cFull}.");
                AddEdge(
                    aId,
                    cId,
                    "tests",
                    "kiểm tra chủ đề",
                    cWeak ? "warning" : "neutral",
                    cWeak ? 0.36 : 0.16,
                    $"Lan truyền thông điệp bậc 2 ('assignment', 'tests', 'concept'): '{mark.Assignment}' kiểm tra chủ đề '{cFull}'.");
            }
        }
        else if (pythonEgoGraph is { ValueKind: JsonValueKind.Object } pyGraph &&
                 pyGraph.TryGetProperty("nodes", out var pyNodes) && pyNodes.ValueKind == JsonValueKind.Array)
        {
            foreach (var n in pyNodes.EnumerateArray())
            {
                var nType = n.TryGetProperty("node_type", out var nt) ? nt.GetString() ?? "" : "";
                if (nType is not ("assignment" or "concept")) continue;
                var nId = n.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? "" : "";
                if (string.IsNullOrEmpty(nId)) continue;
                AddNode(
                    nId,
                    nType,
                    n.TryGetProperty("label", out var lbl) ? lbl.GetString() ?? nId : nId,
                    n.TryGetProperty("ring", out var rProp) ? rProp.GetInt32() : (nType == "concept" ? 2 : 1),
                    n.TryGetProperty("status", out var stProp) ? stProp.GetString() ?? "neutral" : "neutral",
                    n.TryGetProperty("subtitle", out var subProp) ? subProp.GetString() ?? "" : "",
                    n.TryGetProperty("detail", out var detProp) ? detProp.GetString() ?? "" : "",
                    n.TryGetProperty("score", out var scProp) && scProp.ValueKind == JsonValueKind.Number ? scProp.GetDouble() : null);
            }

            if (pyGraph.TryGetProperty("edges", out var pyEdges) && pyEdges.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in pyEdges.EnumerateArray())
                {
                    var rawSrc = e.TryGetProperty("source", out var sProp) ? sProp.GetString() ?? "" : "";
                    var rawDst = e.TryGetProperty("target", out var tProp) ? tProp.GetString() ?? "" : "";
                    var src = rawSrc.StartsWith("student_", StringComparison.Ordinal) ? studentId
                        : (rawSrc == "attendance_reg" ? "attendance_reg" : rawSrc);
                    var dst = rawDst.StartsWith("student_", StringComparison.Ordinal) ? studentId : rawDst;
                    if (!seenNodes.Contains(src) || !seenNodes.Contains(dst)) continue;
                    if (src == studentId && dst is "attendance_reg" or "gpa_foundation" || dst == courseId) continue;

                    AddEdge(
                        src,
                        dst,
                        e.TryGetProperty("relation", out var relProp) ? relProp.GetString() ?? "related" : "related",
                        e.TryGetProperty("label", out var lProp) ? lProp.GetString() ?? "" : "",
                        e.TryGetProperty("status", out var stProp) ? stProp.GetString() ?? "neutral" : "neutral",
                        e.TryGetProperty("weight", out var wProp) && wProp.ValueKind == JsonValueKind.Number ? wProp.GetDouble() : 0.25,
                        e.TryGetProperty("explanation", out var exProp) ? exProp.GetString() ?? "" : "");
                }
            }
        }
        else if (sv.HasAssignmentGrade || sv.TotalAssignments > 0)
        {
            string sumId = "assign_summary";
            bool lowAssign = sv.AssignmentAverageScore < 55 || sv.MissingAssignments > 0;
            string aStatus = sv.AssignmentAverageScore < 50 ? "danger" : (lowAssign ? "warning" : "safe");
            AddNode(
                sumId,
                "assignment",
                $"Bài tập ({sv.CompletedAssignments}/{sv.TotalAssignments})",
                1,
                aStatus,
                $"Điểm TB {sv.AssignmentScore10:0.#}/10",
                $"Tiến độ kiểm tra & bài tập LMS: hoàn thành {sv.CompletedAssignments}/{sv.TotalAssignments} bài, điểm trung bình {sv.AssignmentScore10:0.##}/10.",
                sv.AssignmentAverageScore / 100.0);
            AddEdge(
                studentId,
                sumId,
                lowAssign ? "failed" : "passed",
                $"{sv.AssignmentScore10:0.#}/10",
                aStatus,
                lowAssign ? 0.55 : 0.22,
                $"Tổng hợp cạnh bài tập LMS của sinh viên: {sv.CompletedAssignments}/{sv.TotalAssignments} bài.");
        }

        // Ensure WeakConcepts are always visible as 2-hop nodes
        for (int cIdx = 0; cIdx < ConceptCatalog.Length; cIdx++)
        {
            var cFull = ConceptCatalog[cIdx];
            if (!weakSet.Any(w => cFull.Contains(w, StringComparison.OrdinalIgnoreCase) || w.Contains(cFull.Split('(')[0].Trim(), StringComparison.OrdinalIgnoreCase)))
                continue;

            string cId = $"concept_{cIdx}";
            if (!seenNodes.Contains(cId))
            {
                AddNode(
                    cId,
                    "concept",
                    cFull.Split('(')[0].Trim(),
                    2,
                    sv.RiskLevel == RiskLevel.HighRisk ? "danger" : "warning",
                    "Chủ đề hổng kiến thức",
                    $"Chủ đề kiến thức được mô hình GNN phát hiện cần củng cố: {cFull}.");
                AddEdge(
                    "attendance_reg",
                    cId,
                    "impacts_concept",
                    "cần ôn bù",
                    "warning",
                    0.35,
                    $"Vắng buổi học hoặc điểm bài tập thấp dẫn tới cần củng cố chủ đề '{cFull}'.");
            }
        }

        // 5. Anonymized Peer Cohort Context (Advisor/Admin only; strictly excluded for Student role)
        if (includePeers && classPeers != null)
        {
            var others = classPeers.Where(p => p.Id != sv.Id && !p.IsUnassessed).ToList();
            var picked = new List<(Student Peer, string RoleTag)>();

            var safePeer = others
                .Where(p => p.RiskLevel == RiskLevel.Safe)
                .OrderByDescending(p => p.AttendanceRate)
                .ThenByDescending(p => p.GpaBefore)
                .FirstOrDefault();
            if (safePeer != null) picked.Add((safePeer, "Chuẩn an toàn cùng lớp"));

            var similarPeer = others
                .Where(p => safePeer == null || p.Id != safePeer.Id)
                .OrderBy(p => Math.Abs(p.RiskProbability - sv.RiskProbability))
                .FirstOrDefault();
            if (similarPeer != null) picked.Add((similarPeer, "Đồng môn cùng xu hướng"));

            for (int idx = 0; idx < picked.Count; idx++)
            {
                var (peer, tag) = picked[idx];
                string pId = $"peer_{peer.Id}";
                string pStatus = peer.RiskLevel == RiskLevel.HighRisk ? "danger" : (peer.RiskLevel == RiskLevel.Moderate ? "warning" : "safe");
                AddNode(
                    pId,
                    "peer",
                    $"Đồng môn #{idx + 1}",
                    2,
                    pStatus,
                    $"{tag} · Nguy cơ {Math.Round(peer.RiskProbability * 100)}%",
                    $"Nút đồng môn ẩn danh cùng lớp {sv.ClassName} ({tag}): Chuyên cần {Math.Round(peer.AttendanceRate * 100)}%, GPA {peer.LatestSemesterGpa:F2}/4.0. HGT tổng hợp ngữ cảnh mặt bằng chung của lớp qua nút Lớp học phần.",
                    peer.RiskProbability);
                AddEdge(
                    courseId,
                    pId,
                    "co_enrolled",
                    "cùng lớp học phần",
                    "neutral",
                    0.16,
                    $"Cạnh đồng học tập bậc 2 qua nút Lớp {sv.ClassName} giúp mô hình GNN đối chiếu mặt bằng chung.");
            }
        }

        return new EgoGraphDto
        {
            CenterNodeId = studentId,
            Nodes = nodes,
            Edges = edges,
            Summary = new EgoGraphSummaryDto
            {
                TotalNodes = nodes.Count,
                TotalEdges = edges.Count,
                RiskEdges = edges.Count(e => e.Status is "danger" or "warning"),
                IncludesPeers = includePeers
            }
        };
    }
}
