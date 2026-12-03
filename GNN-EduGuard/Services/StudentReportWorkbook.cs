using System.IO.Compression;
using System.Xml.Linq;
using GNN_EduGuard.Models;

namespace GNN_EduGuard.Services;

public static class StudentReportWorkbook
{
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly (string Title, int Width)[] Columns =
    [
        ("Mã sinh viên", 16), ("Họ và tên", 26), ("Email", 30), ("Lớp", 14),
        ("GPA TB các kỳ (/4)", 20), ("GPA kỳ gần nhất (/4)", 22),
        ("Điểm buổi có mặt", 18), ("Số buổi đã điểm danh", 22),
        ("Tỷ lệ chuyên cần", 18), ("Bài KT/LMS đã làm", 20), ("Tỷ lệ nộp muộn", 18),
        ("Điểm TB KT & LMS (/10)", 24), ("Xác suất nguy cơ", 20), ("Mức cảnh báo", 24),
        ("Yếu tố chính", 52), ("Cảnh báo chuyên cần", 46), ("Cập nhật lần cuối", 24),
        ("Chờ phản hồi", 17), ("Đã cam kết", 16), ("Hoàn tất", 14),
        ("Điểm AI nghỉ học", 22), ("Điểm AI trượt môn", 22), ("Kết luận theo ngưỡng AI", 58)
    ];

    public static byte[] Create(
        IEnumerable<Student> students,
        WeeklyAttendanceStore attendance,
        AssignmentGradeStore grades,
        ILookup<int, InterventionStatus> statuses)
    {
        var rows = new XElement(Sheet + "sheetData");
        AddRow(rows, 1, Columns.Select(column => Text(column.Title, style: 1)));
        int rowNumber = 1;
        foreach (var student in students)
        {
            var weekly = attendance.Read(student.Id);
            var marks = grades.Read(student.Id);
            var completion = grades.ReadCompletion(student.Id, student.ClassName, student.CompletedAssignments, student.TotalAssignments);
            decimal average = marks.Count > 0 ? Math.Round(marks.Average(mark => mark.Score), 2) : (decimal)student.AssignmentAverageScore / 10;
            var history = statuses[student.Id];
            var outcomes = student.OutcomeRisks;
            var level = student.RiskLevel switch
            {
                RiskLevel.Unassessed => "Chưa có dự báo GNN",
                RiskLevel.HighRisk when student.FollowUpLevel == RiskLevel.HighRisk => "Ưu tiên theo dõi cao",
                RiskLevel.HighRisk => "Nguy cơ cao",
                RiskLevel.Moderate => "Nguy cơ vừa",
                _ => "An toàn"
            };
            AddRow(rows, ++rowNumber, [
                Text(student.StudentCode), Text(student.FullName), Text(student.Email), Text(student.ClassName),
                Number(student.HasPreviousGpa ? student.GpaBefore : null, 2),
                Number(student.HasLatestSemesterGpa ? student.LatestSemesterGpa : (student.HasPreviousGpa ? student.GpaBefore : null), 2),
                Number(weekly.Present, 2), Number(weekly.Held),
                Number(weekly.Held == 0 ? null : Math.Round(weekly.Present / weekly.Held, 3), 3),
                Text($"{completion.Completed}/{completion.Total}"),
                Number(student.IsUnassessed ? null : student.LateSubmissionRate, 3),
                Number(student.HasAssignmentGrade ? average : null, 2),
                Number(student.IsUnassessed ? null : student.RiskProbability, 3),
                Text(level), Text(student.TopRiskFactor), Text(weekly.Warnings),
                Number(student.IsUnassessed ? null : student.LastEvaluatedAt.ToOADate(), 4),
                Number(history.Count(x => x == InterventionStatus.PendingResponse)),
                Number(history.Count(x => x == InterventionStatus.Committed)),
                Number(history.Count(x => x == InterventionStatus.Completed)),
                Number(outcomes?.Dropout.Score, 3), Number(outcomes?.CourseFailure.Score, 3),
                Text(outcomes?.Summary ?? WarningOutcomes.Missing)
            ]);
        }

        var worksheet = new XElement(Sheet + "worksheet",
            new XElement(Sheet + "sheetViews", new XElement(Sheet + "sheetView", new XAttribute("workbookViewId", 0),
                new XElement(Sheet + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"),
                    new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
            new XElement(Sheet + "cols", Columns.Select((c, i) => new XElement(Sheet + "col",
                new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("width", c.Width), new XAttribute("customWidth", 1)))),
            rows, new XElement(Sheet + "autoFilter", new XAttribute("ref", $"A1:W{rowNumber}")));

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "[Content_Types].xml", XElement.Parse("""
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                  <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
                </Types>
                """));
            Write(zip, "_rels/.rels", XElement.Parse("""
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """));
            Write(zip, "xl/workbook.xml", XElement.Parse("""
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="Cảnh báo học vụ" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """));
            Write(zip, "xl/_rels/workbook.xml.rels", XElement.Parse("""
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                  <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                </Relationships>
                """));
            Write(zip, "xl/styles.xml", XElement.Parse("""
                <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <numFmts count="1"><numFmt numFmtId="164" formatCode="dd/mm/yyyy hh:mm"/></numFmts>
                  <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts>
                  <fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>
                  <borders count="1"><border/></borders>
                  <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
                  <cellXfs count="5">
                    <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                    <xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/>
                    <xf numFmtId="2" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
                    <xf numFmtId="10" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
                    <xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
                  </cellXfs>
                  <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
                </styleSheet>
                """));
            Write(zip, "xl/worksheets/sheet1.xml", worksheet);
        }
        return buffer.ToArray();
    }

    private static void Write(ZipArchive zip, string path, XElement root)
    {
        using var stream = zip.CreateEntry(path).Open();
        root.Save(stream, SaveOptions.DisableFormatting);
    }

    private static XElement Text(string value, int style = 0) =>
        new(Sheet + "c", new XAttribute("s", style), new XAttribute("t", "inlineStr"),
            new XElement(Sheet + "is", new XElement(Sheet + "t", value)));

    private static XElement Number(object? value, int style = 0) =>
        new(Sheet + "c", new XAttribute("s", style), value == null ? null : new XElement(Sheet + "v", value));

    private static void AddRow(XElement rows, int number, IEnumerable<XElement> cells)
    {
        var row = new XElement(Sheet + "row", new XAttribute("r", number));
        int index = 0;
        foreach (var cell in cells)
        {
            cell.SetAttributeValue("r", $"{(char)('A' + index++)}{number}");
            row.Add(cell);
        }
        rows.Add(row);
    }
}
