using System.IO.Compression;
using GNN_EduGuard.Services;
using Microsoft.AspNetCore.Http;

var passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine("PASS " + name);
    passed++;
}

Check(!AccountSecurity.IsStrongPassword("123456"), "demo password rejected");
Check(!AccountSecurity.IsStrongPassword(new string('a', 50)), "repeated password rejected");
Check(!AccountSecurity.IsStrongPassword(new string('a', 129)), "oversized password rejected");
Check(AccountSecurity.IsStrongPassword("correct horse battery staple"), "long passphrase accepted");
Check(AccountSecurity.UnusableRandomPassword() != AccountSecurity.UnusableRandomPassword(), "provisioned accounts receive different random secrets");

var clock = new TestClock();
var limiter = new LoginAttemptLimiter(clock);
var allowed = 0;
Parallel.For(0, 100, _ => { if (limiter.TryBegin("admin")) Interlocked.Increment(ref allowed); });
Check(allowed == 5, "concurrent attempts limited to five per account");
Check(!limiter.TryBegin("ADMIN"), "case changes cannot bypass account limit");
clock.Now += TimeSpan.FromMinutes(5);
Check(limiter.TryBegin("admin"), "expired account window permits retry");
limiter.Succeeded("admin");
Check(limiter.TryBegin("admin"), "successful login clears failures");

var bounded = new LoginAttemptLimiter(clock, maximumKeys: 2);
Check(bounded.TryBegin("one") && bounded.TryBegin("two") && !bounded.TryBegin("three"), "unknown account flood cannot grow storage beyond cap");
clock.Now += TimeSpan.FromMinutes(5);
Check(bounded.TryBegin("three"), "expired entries release bounded storage");

using (var bytes = new MemoryStream())
{
    using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        for (int i = 0; i < 513; i++) zip.CreateEntry($"part-{i}.xml");
    bytes.Position = 0;
    var rejected = false;
    try { AttendanceWorkbook.ReadRoster(new FormFile(bytes, 0, bytes.Length, "workbook", "oversized.xlsx")); }
    catch (InvalidDataException ex) { rejected = ex.Message.Contains("512"); }
    Check(rejected, "excessive ZIP entry count rejected before XML parsing");
}
using (var bytes = new MemoryStream())
{
    using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
    {
        var zeroes = new byte[16_000_001];
        for (int i = 0; i < 2; i++)
        {
            using var entry = zip.CreateEntry($"part-{i}.xml", CompressionLevel.SmallestSize).Open();
            entry.Write(zeroes);
        }
    }
    bytes.Position = 0;
    var rejected = false;
    try { AttendanceWorkbook.ReadRoster(new FormFile(bytes, 0, bytes.Length, "workbook", "compressed.xlsx")); }
    catch (InvalidDataException ex) { rejected = ex.Message.Contains("32 MB"); }
    Check(rejected, "small compressed upload exceeding aggregate expansion limit rejected");
}
Console.WriteLine($"{passed} account and upload security checks passed.");

sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-12-02T00:00:00Z");
    public override DateTimeOffset GetUtcNow() => Now;
}
