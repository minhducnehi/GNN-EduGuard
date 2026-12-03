using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace GNN_EduGuard.Services;

public static class AttendanceWorkbook
{
    private static XDocument ReadPart(ZipArchive archive, string path)
    {
        var entry = archive.GetEntry(path) ?? throw new InvalidDataException("Thiếu trang tính trong tệp Excel.");
        if (entry.Length > 16_000_000) throw new InvalidDataException("Trang tính vượt quá giới hạn đọc.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            MaxCharactersInDocument = 16_000_000, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null
        });
        return XDocument.Load(reader);
    }

    private static string Normalize(string text) => string.Concat(text.Trim().ToLowerInvariant()
        .Replace('đ', 'd').Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit));

    private static List<(string SheetName, List<Dictionary<string, string>> Rows)> ReadAllSheets(Stream stream)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        // Bound the whole expanded archive, not only each XML part. A small upload
        // can otherwise contain hundreds of individually valid, highly compressed sheets.
        if (archive.Entries.Count > 512 || archive.Entries.Sum(entry => entry.Length) > 32_000_000)
            throw new InvalidDataException("Tệp Excel vượt giới hạn 512 mục hoặc 32 MB sau giải nén.");
        var book = ReadPart(archive, "xl/workbook.xml");
        XNamespace ns = book.Root!.Name.Namespace;
        var sheets = book.Descendants(ns + "sheet").ToList();
        if (sheets.Count == 0) throw new InvalidDataException("Không tìm thấy trang tính đầu tiên.");
        if (sheets.Count > 32) throw new InvalidDataException("Tệp Excel có tối đa 32 trang tính.");

        var links = ReadPart(archive, "xl/_rels/workbook.xml.rels");
        string[] strings = archive.GetEntry("xl/sharedStrings.xml") == null ? [] :
            ReadPart(archive, "xl/sharedStrings.xml").Descendants(ns + "si")
                .Select(item => string.Concat(item.Descendants(ns + "t").Select(t => t.Value))).ToArray();

        string CellValue(XElement cell)
        {
            var text = cell.Element(ns + "v")?.Value ?? "";
            return (string?)cell.Attribute("t") switch
            {
                "s" when int.TryParse(text, out int i) && i >= 0 && i < strings.Length => strings[i].Trim(),
                "s" => throw new InvalidDataException("Ô văn bản Excel không hợp lệ."),
                "inlineStr" => string.Concat(cell.Descendants(ns + "t").Select(t => t.Value)).Trim(),
                _ => text.Trim()
            };
        }

        var result = new List<(string, List<Dictionary<string, string>>)>();
        var sheetPaths = new HashSet<string>(StringComparer.Ordinal);
        int totalRows = 0, totalCells = 0;
        foreach (var sheet in sheets)
        {
            var sName = (string?)sheet.Attribute("name") ?? "Sheet";
            var id = sheet.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value;
            var target = links.Root!.Elements().FirstOrDefault(e => (string?)e.Attribute("Id") == id)?.Attribute("Target")?.Value;
            if (string.IsNullOrWhiteSpace(target)) continue;
            var sheetPath = new Uri(new Uri("https://workbook.local/xl/workbook.xml"), target).AbsolutePath.TrimStart('/');
            if (!sheetPaths.Add(sheetPath)) throw new InvalidDataException("Trang tính bị tham chiếu lặp.");
            if (archive.GetEntry(sheetPath) == null) continue;

            var sheetRows = new List<Dictionary<string, string>>();
            foreach (var row in ReadPart(archive, sheetPath).Descendants(ns + "row"))
            {
                if (++totalRows > 25000) throw new InvalidDataException("Tệp Excel có tối đa 25.000 dòng.");
                var cells = new Dictionary<string, string>();
                foreach (var cell in row.Elements(ns + "c"))
                {
                    if (++totalCells > 250000) throw new InvalidDataException("Tệp Excel có quá nhiều ô dữ liệu.");
                    string column = string.Concat(((string?)cell.Attribute("r") ?? "").TakeWhile(char.IsLetter));
                    cells[column] = CellValue(cell);
                }
                sheetRows.Add(cells);
            }
            result.Add((sName, sheetRows));
        }

        if (result.Count == 0) throw new InvalidDataException("Không tìm thấy trang tính hợp lệ.");
        return result;
    }

    private static IEnumerable<Dictionary<string, string>> ReadRows(Stream stream) =>
        ReadAllSheets(stream)[0].Rows;

    private static string? CodeColumn(Dictionary<string, string> cells) =>
        cells.FirstOrDefault(c => Normalize(c.Value) is "masinhvien" or "masosinhvien" or "mssv" or "masv" or "studentcode").Key;

    private static double ParseGpaValue(string raw, string studentCode)
    {
        if (!double.TryParse(raw.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var val) ||
            !double.IsFinite(val) || val is < 0 or > 4)
        {
            throw new InvalidDataException($"GPA của {studentCode} phải từ 0 đến 4.");
        }
        return val;
    }

    public static List<RosterEntry> ReadRoster(IFormFile? workbook, string? defaultClassName = null)
    {
        if (workbook == null || workbook.Length is < 1 or > 5242880 ||
            !string.Equals(Path.GetExtension(workbook.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Chọn tệp Excel .xlsx tối đa 5 MB.");

        var fallbackClass = UserAccountStore.NormalizeClassName(defaultClassName);
        var entries = new List<RosterEntry>();
        string? code = null, name = null, group = null, mail = null, gpaCumulativeCol = null, gpaLatestCol = null;
        List<(int SemOrder, string ColKey)> semesterGpaCols = [];

        try
        {
            using var stream = workbook.OpenReadStream();
            foreach (var cells in ReadRows(stream))
            {
                if (code == null)
                {
                    code = CodeColumn(cells);
                    if (code == null) continue;
                    string? Column(params string[] aliases) =>
                        cells.FirstOrDefault(c => aliases.Contains(Normalize(c.Value))).Key;

                    name = Column("hovaten", "hoten", "hotensinhvien", "fullname");
                    group = Column("lop", "malop", "tenlop", "classname");
                    mail = Column("email", "emailtruong", "emailcanhan", "gmail", "gmailgialap", "mail", "homthu");
                    gpaCumulativeCol = Column("gpa", "gpatichluy", "gpatb", "gpatrungbinh", "gpatruoc", "gpatruocky4");
                    gpaLatestCol = Column("gpahktruoc", "gpakytruoc", "gpakygannhat", "gpagannhat");

                    // Detect multi-semester GPA columns (e.g., GPA_HK1, GPA_HK2, GPA_HK3, GPA_HK4)
                    foreach (var kv in cells)
                    {
                        var norm = Normalize(kv.Value);
                        var m = Regex.Match(norm, @"^gpa(?:hk|hocky|ky)(\d+)$");
                        if (m.Success && int.TryParse(m.Groups[1].Value, out int semNo))
                        {
                            semesterGpaCols.Add((semNo, kv.Key));
                        }
                    }
                    semesterGpaCols.Sort((a, b) => a.SemOrder.CompareTo(b.SemOrder));

                    if (name == null || (group == null && fallbackClass.Length == 0))
                        throw new InvalidDataException("Cần có các cột MSSV, Họ và tên và Lớp (hoặc chọn sẵn Lớp khi tải lên).");
                    continue;
                }

                if (cells.Values.All(string.IsNullOrWhiteSpace)) continue;
                string Value(string? column) => column == null ? "" : cells.GetValueOrDefault(column, "");
                var resolvedClass = group != null && Value(group).Length > 0 ? Value(group).Trim() : fallbackClass;
                if (fallbackClass.Length > 0 && group != null && Value(group).Length > 0 &&
                    !string.Equals(Value(group).Trim(), fallbackClass, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Tệp chứa lớp '{Value(group).Trim()}' không khớp với lớp đang chọn '{fallbackClass}'.");

                var entry = new RosterEntry(Value(code), Value(name), resolvedClass, Value(mail), null);
                if (entry.StudentCode.Length == 0 || entry.FullName.Length == 0 || entry.ClassName.Length == 0)
                    throw new InvalidDataException($"Thiếu MSSV, họ tên hoặc lớp tại bản ghi thứ {entries.Count + 1}.");
                if (entry.Email.Length > 0 && (!System.Net.Mail.MailAddress.TryCreate(entry.Email, out var address)
                    || address.Address != entry.Email))
                    throw new InvalidDataException($"Email của {entry.StudentCode} không hợp lệ.");

                var semValues = new List<double>();
                foreach (var (_, colKey) in semesterGpaCols)
                {
                    if (Value(colKey) is { Length: > 0 } rawSem)
                        semValues.Add(ParseGpaValue(rawSem, entry.StudentCode));
                }

                double? cumGpa = null;
                double? latGpa = null;

                if (semValues.Count > 0)
                {
                    // Trung bình cộng tất cả các kỳ + Kỳ gần nhất
                    cumGpa = Math.Round(semValues.Average(), 2);
                    latGpa = Math.Round(semValues[^1], 2);
                }

                if (Value(gpaCumulativeCol) is { Length: > 0 } rawCum)
                    cumGpa = Math.Round(ParseGpaValue(rawCum, entry.StudentCode), 2);

                if (Value(gpaLatestCol) is { Length: > 0 } rawLat)
                    latGpa = Math.Round(ParseGpaValue(rawLat, entry.StudentCode), 2);

                if (cumGpa.HasValue && !latGpa.HasValue) latGpa = cumGpa;
                if (!cumGpa.HasValue && latGpa.HasValue) cumGpa = latGpa;

                if (cumGpa.HasValue || latGpa.HasValue)
                    entry = entry with { PreviousGpa = cumGpa, LatestSemesterGpa = latGpa };

                entries.Add(entry);
            }
        }
        catch (Exception ex) when (ex is XmlException or UriFormatException)
        {
            throw new InvalidDataException("Không đọc được bảng tính. Hãy lưu lại tệp dạng .xlsx.", ex);
        }

        if (entries.Count == 0)
            throw new InvalidDataException("Trang tính đầu tiên cần tiêu đề MSSV, Họ và tên, Lớp và ít nhất một sinh viên.");
        return entries;
    }

    public static Dictionary<string, GradeImportItem> ReadGradeDetails(Stream stream, int? filterSession = null, string? filterAssignment = null)
    {
        var sheets = ReadAllSheets(stream);
        string? targetAssignNorm = string.IsNullOrWhiteSpace(filterAssignment) ? null : Normalize(filterAssignment);
        bool sawAnyGradeSheet = false;

        foreach (var (_, rows) in sheets)
        {
            string? codeColumn = null, gradeColumn = null, statusColumn = null, sessionColumn = null, assignColumn = null;
            var grades = new Dictionary<string, GradeImportItem>(StringComparer.OrdinalIgnoreCase);

            // Trong tệp nhiều sheet (VD: Lop_L01.xlsx có cả sheet Kiem_tra và Bai_tap), kiểm tra xem sheet hiện tại có chứa mã bài đang chọn không
            bool sheetHasMatchingAssignCode = false;
            if (sheets.Count > 1 && targetAssignNorm != null)
            {
                string? probeAssignCol = null;
                foreach (var r in rows)
                {
                    if (probeAssignCol == null)
                    {
                        if (CodeColumn(r) != null)
                            probeAssignCol = r.FirstOrDefault(c => Normalize(c.Value) is "mabaitap" or "mabaikt" or "baitap" or "tenbaitap" or "assignment").Key;
                        continue;
                    }
                    if (probeAssignCol != null)
                    {
                        var valNorm = Normalize(r.GetValueOrDefault(probeAssignCol, ""));
                        if (valNorm.Length > 0 && (valNorm == targetAssignNorm || targetAssignNorm.Contains(valNorm)))
                        {
                            sheetHasMatchingAssignCode = true;
                            break;
                        }
                    }
                }
            }

            foreach (var cells in rows)
            {
                if (codeColumn == null)
                {
                    var candidateCode = CodeColumn(cells);
                    if (candidateCode == null) continue;
                    var candidateGrade = cells.FirstOrDefault(c =>
                        Normalize(c.Value) is "diem" or "diemkt" or "diembaitap" or "diemso" or "diemkiemtra" or "diemquatrinh" or "score").Key;
                    if (candidateGrade == null)
                    {
                        // Sheet này là sheet danh sách SV (không có cột điểm) -> thử sheet kế tiếp (VD: Kiem_tra / Bai_tap)
                        break;
                    }
                    sawAnyGradeSheet = true;
                    codeColumn = candidateCode;
                    gradeColumn = candidateGrade;
                    statusColumn = cells.FirstOrDefault(c => Normalize(c.Value) is "trangthai" or "trangthainop" or "tinhtrang" or "status").Key;
                    sessionColumn = cells.FirstOrDefault(c => Normalize(c.Value) is "buoi" or "buoihoc" or "tuan" or "session").Key;
                    assignColumn = cells.FirstOrDefault(c => Normalize(c.Value) is "mabaitap" or "mabaikt" or "baitap" or "tenbaitap" or "assignment").Key;

                    // Nếu tệp có nhiều sheet và sheet này có cột mã bài (VD: Ma_bai_KT) nhưng không khớp mã bài đang nhập (VD: BT04) thì sang sheet kế tiếp
                    if (sheets.Count > 1 && targetAssignNorm != null && assignColumn != null && !sheetHasMatchingAssignCode)
                    {
                        codeColumn = null;
                        break;
                    }
                    continue;
                }

                if (cells.Values.All(string.IsNullOrWhiteSpace)) continue;
                var code = cells.GetValueOrDefault(codeColumn, "").Trim();
                if (code.Length == 0) continue;

                // Nếu file chứa nhiều buổi (như sheet Bai_tap hoặc Kiem_tra tổng hợp), lọc đúng buổi đang chọn
                if (filterSession.HasValue && sessionColumn != null)
                {
                    var rawBuoi = cells.GetValueOrDefault(sessionColumn, "").Trim();
                    if (rawBuoi.Length > 0 && int.TryParse(rawBuoi, out int rowSession) && rowSession != filterSession.Value)
                        continue;
                }

                // Nếu trên cùng sheet có nhiều mã bài khác nhau và sheet có mã khớp với tên bài chọn thì lọc đúng mã bài
                if (sheetHasMatchingAssignCode && targetAssignNorm != null && assignColumn != null)
                {
                    var rawAssign = Normalize(cells.GetValueOrDefault(assignColumn, ""));
                    if (rawAssign.Length > 0 && rawAssign != targetAssignNorm && !targetAssignNorm.Contains(rawAssign))
                        continue;
                }

                var text = cells.GetValueOrDefault(gradeColumn!, "").Trim();
                var rawStatus = statusColumn == null ? "" : Normalize(cells.GetValueOrDefault(statusColumn, ""));

                bool isMissed = rawStatus is "vangkiemtra" or "vang" or "vangthi" or "chuanop" or "khongnop" or "missing" or "absent";
                bool isLate = rawStatus is "noptre" or "tre" or "muon" or "late" or "trehan";

                GradeImportItem item;
                if (isMissed || text.Length == 0)
                {
                    // Quy tắc bắt buộc: Vắng kiểm tra / Chưa nộp bài tập tính thẳng 0 điểm vào bài đó!
                    item = new GradeImportItem(0m, Submitted: false, IsLate: false);
                }
                else
                {
                    if (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out var grade) || grade is < 0 or > 10)
                        throw new InvalidDataException($"Kiểm tra MSSV và điểm từ 0 đến 10 tại dòng {code}.");
                    item = new GradeImportItem(grade, Submitted: true, IsLate: isLate);
                }

                if (grades.TryGetValue(code, out var previous) && previous.Score != item.Score)
                    throw new InvalidDataException($"Mã {code} có hai điểm khác nhau trong file.");
                grades[code] = item;
            }

            if (codeColumn != null && grades.Count > 0)
            {
                return grades;
            }
        }

        if (sawAnyGradeSheet)
            throw new InvalidDataException("Không tìm thấy dòng điểm phù hợp cho buổi học đã chọn.");

        throw new InvalidDataException("Cần có cột Điểm (hoặc Diem_KT / Diem_bai_tap) trên cùng dòng với MSSV.");
    }

    public static Dictionary<string, decimal> ReadGrades(Stream stream) =>
        ReadGradeDetails(stream).ToDictionary(kv => kv.Key, kv => kv.Value.Score, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Đọc file điểm danh theo quy tắc:
    /// - Có mặt = 1.0 điểm buổi học (Full 1Đ)
    /// - Đi muộn = 0.5 điểm buổi học (-0.5Đ)
    /// - Vắng / Vắng có phép / Vắng không phép = 0.0 điểm buổi học
    /// </summary>
    public static Dictionary<string, double> ReadCredits(Stream stream)
    {
        string? codeColumn = null, statusColumn = null;
        int? declaredPresent = null;
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var cells in ReadRows(stream))
        {
            var countLabel = cells.Values.Any(v => Normalize(v.TrimEnd(':')) is
                "sosinhviencomat" or "soluongsinhviencomat" or "soluongsinhviendihoc" or "tongsocomat");
            if (countLabel)
            {
                var counts = cells.Values.Select(v => int.TryParse(v, out int n) ? (int?)n : null)
                    .Where(n => n.HasValue).ToArray();
                if (counts.Length != 1 || counts[0] < 0 || (declaredPresent.HasValue && declaredPresent != counts[0]))
                    throw new InvalidDataException("Dòng tổng số có mặt cần có một số nguyên duy nhất.");
                declaredPresent = counts[0];
                continue;
            }

            if (codeColumn == null)
            {
                codeColumn = CodeColumn(cells);
                if (codeColumn != null)
                    statusColumn = cells.FirstOrDefault(c => Normalize(c.Value) is
                        "trangthai" or "tinhtrang" or "trangthaidiemdanh" or "diemdanh" or "comat" or "attendance" or "status").Key;
                continue;
            }

            var code = cells.GetValueOrDefault(codeColumn, "").Trim();
            if (code.Length == 0 || Normalize(code) is "tong" or "tongcong" or "soluongsinhvien") continue;

            double credit = statusColumn == null
                ? 1.0
                : Normalize(cells.GetValueOrDefault(statusColumn, "")) switch
                {
                    "comat" or "co" or "x" or "1" or "present" or "dihoc" => 1.0,
                    "dimuon" or "muon" or "ditre" or "tre" or "late" or "05" => 0.5,
                    "vang" or "vangmat" or "nghi" or "0" or "absent" or "vangkhongphep" or "vangcophep" or "cophep" or "khongphep" => 0.0,
                    _ => throw new InvalidDataException($"Trạng thái của {code} chưa rõ. Hỗ trợ: Có mặt (1Đ), Đi muộn (-0.5Đ), Vắng / Vắng có phép / Vắng không phép (0Đ).")
                };

            if (result.TryGetValue(code, out double previous) && Math.Abs(previous - credit) > 1e-6)
                throw new InvalidDataException($"Mã {code} có hai trạng thái điểm danh khác nhau trong cùng file.");
            result[code] = credit;
        }

        if (codeColumn == null || result.Count == 0)
            throw new InvalidDataException("Cần có cột MSSV và ít nhất một mã sinh viên trong trang tính đầu tiên.");

        if (declaredPresent.HasValue)
        {
            var attendedPersons = result.Values.Count(c => c > 0);
            var fullPresent = result.Values.Count(c => c >= 0.99);
            if (declaredPresent.Value != attendedPersons && declaredPresent.Value != fullPresent)
                throw new InvalidDataException("Tổng số có mặt trong file khác với số mã được đánh dấu đi học. Chưa ghi điểm danh.");
        }

        return result;
    }

    public static Dictionary<string, bool> Read(Stream stream) =>
        ReadCredits(stream).ToDictionary(kv => kv.Key, kv => kv.Value > 0, StringComparer.OrdinalIgnoreCase);

    public record ClassGradeBatch(
        string SheetName,
        int Session,
        string AssignmentName,
        Dictionary<string, GradeImportItem> StudentGrades);

    public record ClassAttendanceBatch(
        string SheetName,
        int Session,
        Dictionary<string, double> StudentCredits);

    public record ClassPackageParseResult(
        List<RosterEntry> Students,
        List<ClassAttendanceBatch> AttendanceBatches,
        List<ClassGradeBatch> GradeBatches,
        List<string> DetectedSheets);

    /// <summary>
    /// Đọc trọn gói 1 tệp Excel nhiều sheet (VD: Lop_L01.xlsx gồm các sheet Sinh_vien + Kiem_tra + Bai_tap + Diem_danh).
    /// </summary>
    public static ClassPackageParseResult ReadFullClassPackage(IFormFile? workbook, string? defaultClassName = null)
    {
        if (workbook == null || workbook.Length is < 1 or > 8_388_608 ||
            !string.Equals(Path.GetExtension(workbook.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Chọn tệp Excel .xlsx tối đa 8 MB.");

        var students = ReadRoster(workbook, defaultClassName);
        using var stream = workbook.OpenReadStream();
        var sheets = ReadAllSheets(stream);
        var sheetNames = sheets.Select(s => s.SheetName).ToList();

        var gradeBatches = new List<ClassGradeBatch>();
        var attendanceBatches = new List<ClassAttendanceBatch>();

        foreach (var (sName, rows) in sheets)
        {
            string? codeCol = null, gradeCol = null, statusCol = null, sessionCol = null, assignCol = null, attStatusCol = null;
            var groupedGrades = new Dictionary<(int Session, string Assign), Dictionary<string, GradeImportItem>>();
            var groupedAttendance = new Dictionary<int, Dictionary<string, double>>();

            foreach (var cells in rows)
            {
                if (codeCol == null)
                {
                    var candCode = CodeColumn(cells);
                    if (candCode == null) continue;

                    gradeCol = cells.FirstOrDefault(c =>
                        Normalize(c.Value) is "diem" or "diemkt" or "diembaitap" or "diemso" or "diemkiemtra" or "diemquatrinh" or "score").Key;
                    statusCol = cells.FirstOrDefault(c =>
                        Normalize(c.Value) is "trangthai" or "trangthainop" or "tinhtrang" or "status").Key;
                    sessionCol = cells.FirstOrDefault(c =>
                        Normalize(c.Value) is "buoi" or "buoihoc" or "tuan" or "session").Key;
                    assignCol = cells.FirstOrDefault(c =>
                        Normalize(c.Value) is "mabaitap" or "mabaikt" or "baitap" or "tenbaitap" or "assignment").Key;

                    if (gradeCol == null)
                    {
                        attStatusCol = cells.FirstOrDefault(c =>
                            Normalize(c.Value) is "trangthaidiemdanh" or "diemdanh" or "comat" or "attendance"
                            || (Normalize(sName).Contains("diemdanh") && Normalize(c.Value) is "trangthai" or "tinhtrang" or "status")).Key;
                    }

                    if (gradeCol == null && attStatusCol == null)
                    {
                        // Roster-only sheet (already parsed via ReadRoster)
                        break;
                    }

                    codeCol = candCode;
                    continue;
                }

                if (cells.Values.All(string.IsNullOrWhiteSpace)) continue;
                var stCode = cells.GetValueOrDefault(codeCol, "").Trim();
                if (stCode.Length == 0) continue;

                int sess = 1;
                if (sessionCol != null && int.TryParse(cells.GetValueOrDefault(sessionCol, "").Trim(), out int parsedSess))
                {
                    sess = Math.Clamp(parsedSess, 1, 9);
                }

                if (gradeCol != null)
                {
                    var assignName = assignCol != null ? cells.GetValueOrDefault(assignCol, "").Trim() : "";
                    if (assignName.Length == 0) assignName = $"{sName}_B{sess}";

                    var rawVal = cells.GetValueOrDefault(gradeCol, "").Trim();
                    var rawStat = statusCol == null ? "" : Normalize(cells.GetValueOrDefault(statusCol, ""));
                    bool isMissed = rawStat is "vangkiemtra" or "vang" or "vangthi" or "chuanop" or "khongnop" or "missing" or "absent";
                    bool isLate = rawStat is "noptre" or "tre" or "muon" or "late" or "trehan";

                    GradeImportItem gItem;
                    if (isMissed || rawVal.Length == 0)
                    {
                        gItem = new GradeImportItem(0m, Submitted: false, IsLate: false);
                    }
                    else
                    {
                        if (!decimal.TryParse(rawVal.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var sc) || sc is < 0 or > 10)
                            throw new InvalidDataException($"Điểm của {stCode} tại sheet '{sName}' phải từ 0 đến 10.");
                        gItem = new GradeImportItem(sc, Submitted: true, IsLate: isLate);
                    }

                    if (!groupedGrades.TryGetValue((sess, assignName), out var dict))
                    {
                        dict = new Dictionary<string, GradeImportItem>(StringComparer.OrdinalIgnoreCase);
                        groupedGrades[(sess, assignName)] = dict;
                    }
                    dict[stCode] = gItem;
                }
                else if (attStatusCol != null)
                {
                    var normSt = Normalize(cells.GetValueOrDefault(attStatusCol, ""));
                    double cred = normSt switch
                    {
                        "comat" or "co" or "x" or "1" or "present" or "dihoc" => 1.0,
                        "dimuon" or "muon" or "ditre" or "tre" or "late" or "05" => 0.5,
                        _ => 0.0
                    };
                    if (!groupedAttendance.TryGetValue(sess, out var dict))
                    {
                        dict = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                        groupedAttendance[sess] = dict;
                    }
                    dict[stCode] = cred;
                }
            }

            foreach (var kv in groupedGrades.OrderBy(k => k.Key.Session).ThenBy(k => k.Key.Assign))
            {
                gradeBatches.Add(new ClassGradeBatch(sName, kv.Key.Session, kv.Key.Assign, kv.Value));
            }
            foreach (var kv in groupedAttendance.OrderBy(k => k.Key))
            {
                attendanceBatches.Add(new ClassAttendanceBatch(sName, kv.Key, kv.Value));
            }
        }

        return new ClassPackageParseResult(students, attendanceBatches, gradeBatches, sheetNames);
    }
}
