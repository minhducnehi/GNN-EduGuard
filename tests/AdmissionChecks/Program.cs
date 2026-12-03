using System.Collections.Concurrent;
using System.Net;
using GNN_EduGuard.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}
static IConfiguration Config(params (string Key, string Value)[] values) =>
    new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

var clock = new ManualClock();
var queue = new WaitingRoomService(Config(), clock);
var first = Enumerable.Range(0, 100).Select(_ => queue.Enter(null)).ToArray();
var second = Enumerable.Range(0, 100).Select(_ => queue.Enter(null)).ToArray();
var third = queue.Enter(null);
Check(first.All(t => t.Admitted && t.Room == 1), "first 100 tickets admitted into room 1");
Check(second.All(t => !t.Admitted && t.Room == 2) && third.Room == 3, "101..200 wait in room 2; 201 waits in room 3");
Check(queue.Enter(second[0].Token).Token == second[0].Token, "polling reuses same ticket");
foreach (var ticket in first.Take(99)) queue.Release(ticket.Token);
Check(!queue.Enter(second[0].Token).Admitted, "next room cannot enter while one current member remains");
queue.Release(first[99].Token);
Check(queue.Enter(second[0].Token).Admitted && !queue.Enter(third.Token).Admitted, "draining room opens only next cohort");
Check(!queue.Enter(new string('a', 64)).Admitted, "invented bearer token cannot bypass FIFO");

var bounded = new WaitingRoomService(Config(("WaitingRoom:MaxTickets", "100")), clock);
Parallel.For(0, 100, _ => bounded.Enter(null));
Check(bounded.Enter(null).Full, "queue storage has hard capacity");
var parallelQueue = new WaitingRoomService(Config(), clock);
var arrivals = new ConcurrentBag<Admission>();
Parallel.For(0, 1200, _ => arrivals.Add(parallelQueue.Enter(null)));
Check(arrivals.Count(a => a.Admitted) == 100 && arrivals.Select(a => a.Token).Distinct().Count() == 1200,
    "1200 simultaneous arrivals: exactly 100 admitted; all tickets unique");
Check(arrivals.GroupBy(a => a.Room).All(g => g.Count() == 100), "parallel cohort allocation stays at 100 per room");

var expiryClock = new ManualClock();
var expiryQueue = new WaitingRoomService(Config(("WaitingRoom:ActiveSeconds", "60")), expiryClock);
var active = Enumerable.Range(0, 100).Select(_ => expiryQueue.Enter(null)).ToArray();
var waiting = expiryQueue.Enter(null);
expiryClock.Advance(59);
expiryQueue.Enter(active[0].Token);
expiryQueue.Enter(waiting.Token);
expiryClock.Advance(2);
Check(expiryQueue.Enter(waiting.Token).Admitted, "absolute room deadline cannot be extended by polling");
var rejoined = expiryQueue.Enter(active[0].Token);
Check(rejoined.Token != active[0].Token && rejoined.Room == 2, "expired token gets a new ticket in the last available cohort");
var idleClock = new ManualClock();
var idleQueue = new WaitingRoomService(Config(), idleClock);
var abandoned = idleQueue.Enter(null);
idleClock.Advance(121);
Check(idleQueue.Enter(abandoned.Token).Token != abandoned.Token, "abandoned ticket reclaimed after idle timeout");
var skipClock = new ManualClock();
var skipQueue = new WaitingRoomService(Config(), skipClock);
for (var i = 0; i < 200; i++) skipQueue.Enter(null);
var survivor = skipQueue.Enter(null);
skipClock.Advance(110);
skipQueue.Enter(survivor.Token);
skipClock.Advance(11);
Check(skipQueue.Enter(survivor.Token).Admitted, "abandoned waiting cohort does not block the next live room");

// Run the real middleware on loopback without DB, email or AI dependencies.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.AddWebSecurity();
var app = builder.Build();
app.UseRouting();
app.UseRateLimiter();
app.UseMiddleware<WaitingRoomMiddleware>();
app.MapGet("/api/protected", () => Results.Ok(new { reached = true }));
app.MapPost("/api/protected", () => Results.Ok(new { reached = true }));
app.MapPost("/api/portal/logout", () => Results.Ok());
await app.StartAsync();
try
{
    using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.Single()) };
    for (var i = 0; i < 100; i++)
    {
        using var response = await client.GetAsync("/api/protected");
        if (response.StatusCode != HttpStatusCode.OK) throw new Exception("Admission HTTP setup failed " + response.StatusCode);
    }
    using var waitingResponse = await client.GetAsync("/api/protected");
    Check(waitingResponse.StatusCode == HttpStatusCode.TooManyRequests, "direct API access requires admission");
    Check(waitingResponse.Headers.RetryAfter is not null, "overload includes Retry-After");
    var cookie = waitingResponse.Headers.GetValues("Set-Cookie").First();
    Check(cookie.Contains("httponly", StringComparison.OrdinalIgnoreCase) && cookie.Contains("samesite=lax", StringComparison.OrdinalIgnoreCase), "admission cookie HttpOnly and SameSite");
    using var post = new HttpRequestMessage(HttpMethod.Post, "/api/protected");
    post.Headers.Add("Cookie", cookie.Split(';')[0]);
    using var blocked = await client.SendAsync(post);
    Check(blocked.StatusCode == HttpStatusCode.TooManyRequests, "POST cannot skip waiting room");
    using var signout = await client.PostAsync("/api/portal/logout", null);
    Check(signout.IsSuccessStatusCode, "session revocation remains reachable while waiting");
    using var spoof = new HttpRequestMessage(HttpMethod.Get, "/api/protected");
    spoof.Headers.Add("Cookie", WaitingRoomMiddleware.CookieName + "=" + new string('0', 64));
    using var spoofed = await client.SendAsync(spoof);
    Check(spoofed.StatusCode == HttpStatusCode.TooManyRequests, "forged admission cookie rejected");
    using var browser = new HttpRequestMessage(HttpMethod.Get, "/Account/Login");
    browser.Headers.Add("Accept", "text/html");
    using var redirect = await client.SendAsync(browser);
    Check(redirect.StatusCode == HttpStatusCode.Found && redirect.Headers.Location!.OriginalString.StartsWith("/waiting-room?"), "browser redirected to room before login");
    using var statusRequest = new HttpRequestMessage(HttpMethod.Get, "/waiting-room/status");
    statusRequest.Headers.Add("Cookie", cookie.Split(';')[0]);
    using var status = await client.SendAsync(statusRequest);
    Check(status.IsSuccessStatusCode && (await status.Content.ReadAsStringAsync()).Contains("\"admitted\":false"), "status polling works while app is gated");
}
finally { await app.StopAsync(); await app.DisposeAsync(); }

var limitBuilder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
limitBuilder.Logging.ClearProviders();
limitBuilder.WebHost.UseUrls("http://127.0.0.1:0");
limitBuilder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
limitBuilder.AddWebSecurity();
var limitedApp = limitBuilder.Build();
limitedApp.UseRouting();
limitedApp.UseRateLimiter();
limitedApp.MapPost("/{**path}", () => Results.Ok());
var inFlight = 0;
var peak = 0;
limitedApp.MapGet("/work", async () =>
{
    var current = Interlocked.Increment(ref inFlight);
    int previous;
    do { previous = Volatile.Read(ref peak); }
    while (current > previous && Interlocked.CompareExchange(ref peak, current, previous) != previous);
    try { await Task.Delay(250); return Results.Ok(); }
    finally { Interlocked.Decrement(ref inFlight); }
});
await limitedApp.StartAsync();
try
{
    using var client = new HttpClient { BaseAddress = new Uri(limitedApp.Urls.Single()) };
    var paths = new[] { "/Account/Login", "/API/PORTAL/LOGIN/", "/Account/WarningReply/", "/api/portal/warning-reply" };
    for (var i = 0; i < 31; i++)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, paths[i % paths.Length]);
        request.Headers.Add("X-Forwarded-For", "198.51.100." + i);
        using var result = await client.SendAsync(request);
        if (i < 30 && !result.IsSuccessStatusCode) throw new Exception("Unexpected login limit before threshold");
        if (i == 30) Check(result.StatusCode == HttpStatusCode.TooManyRequests && result.Headers.RetryAfter is not null,
            "login/reply aliases share IP limit, including case/trailing slash and spoofed IP headers");
    }
    var burst = await Task.WhenAll(Enumerable.Range(0, 80).Select(_ => client.GetAsync("/work")));
    Check(peak <= 32 && burst.Any(r => r.StatusCode == HttpStatusCode.TooManyRequests) &&
        burst.All(r => r.IsSuccessStatusCode || r.StatusCode == HttpStatusCode.TooManyRequests),
        "80 overlapping HTTP requests: at most 32 executing, excess rejected without queued work");
    foreach (var response in burst) response.Dispose();
}
finally { await limitedApp.StopAsync(); await limitedApp.DisposeAsync(); }
Console.WriteLine("All admission checks passed.");

sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(int seconds) => _now += TimeSpan.FromSeconds(seconds);
}
