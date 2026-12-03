using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http.Features;

namespace GNN_EduGuard.Security;

public static class WebSecurity
{
    public static void AddWebSecurity(this WebApplicationBuilder builder)
    {
        if (!builder.Environment.IsDevelopment())
        {
            var hosts = builder.Configuration["AllowedHosts"];
            if (string.IsNullOrWhiteSpace(hosts) || hosts.Split(';').Any(h => h.Trim() == "*"))
                throw new InvalidOperationException("Set AllowedHosts to the public domain before Production startup.");
            if ((builder.Configuration["AI_SERVICE_API_KEY"]?.Length ?? 0) < 32)
                throw new InvalidOperationException("Production requires AI_SERVICE_API_KEY with at least 32 random characters.");
            if (builder.Configuration.GetValue<bool>("ASPNETCORE_FORWARDEDHEADERS_ENABLED") ||
                builder.Configuration.GetValue<bool>("DOTNET_FORWARDEDHEADERS_ENABLED") ||
                builder.Configuration.GetValue<bool>("ForwardedHeaders_Enabled"))
                throw new InvalidOperationException("Use Security:KnownProxies instead of unrestricted forwarded headers.");
        }
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            o.Limits.MaxRequestBodySize = 6 * 1024 * 1024;
            o.Limits.MaxConcurrentConnections = 1024;
            o.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
            o.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
            o.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(30);
        });
        builder.Services.Configure<FormOptions>(o =>
        {
            o.MultipartBodyLengthLimit = 6 * 1024 * 1024;
            o.ValueLengthLimit = 65536;
            o.ValueCountLimit = 2048;
        });
        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            o.ForwardLimit = 1;
            o.KnownProxies.Clear();
            o.KnownIPNetworks.Clear();
            // An empty trusted list trusts everybody, so retain loopback as the baseline.
            o.KnownProxies.Add(IPAddress.Loopback);
            o.KnownProxies.Add(IPAddress.IPv6Loopback);
            foreach (var ip in (builder.Configuration["Security:KnownProxies"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                o.KnownProxies.Add(IPAddress.Parse(ip));
        });
        builder.Services.AddAntiforgery(o =>
        {
            o.HeaderName = "RequestVerificationToken";
            o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        });
        builder.Services.AddSingleton<WaitingRoomService>();
        var perIp = Math.Clamp(builder.Configuration.GetValue("RateLimits:RequestsPerIpPerMinute", 600), 30, 60000);
        builder.Services.AddRateLimiter(o =>
        {
            o.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(_ => RateLimitPartition.GetFixedWindowLimiter("global", _ => Window(300, 1))),
                PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => Window(perIp, 60))),
                PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                    HttpMethods.IsPost(ctx.Request.Method) && IsSensitiveAnonymousPost(ctx.Request.Path)
                    ? RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => Window(30, 60))
                    : RateLimitPartition.GetNoLimiter("other")),
                PartitionedRateLimiter.Create<HttpContext, string>(_ => RateLimitPartition.GetConcurrencyLimiter("concurrency", _ => new ConcurrencyLimiterOptions { PermitLimit = 32, QueueLimit = 0 })));
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (ctx, ct) =>
            {
                var retry = ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var after) ? Math.Ceiling(after.TotalSeconds) : 5;
                ctx.HttpContext.Response.Headers.RetryAfter = Math.Max(1, retry).ToString(System.Globalization.CultureInfo.InvariantCulture);
                await ctx.HttpContext.Response.WriteAsJsonAsync(new { error = "rate_limited", message = "Hệ thống đang bận. Vui lòng thử lại sau." }, ct);
            };
        });
    }

    private static FixedWindowRateLimiterOptions Window(int limit, int seconds) => new()
    {
        PermitLimit = limit, Window = TimeSpan.FromSeconds(seconds), QueueLimit = 0, AutoReplenishment = true
    };

    private static bool IsSensitiveAnonymousPost(PathString path) =>
        new[] { "/Account/Login", "/api/portal/login", "/Account/WarningReply", "/api/portal/warning-reply" }
            .Any(p => string.Equals(path.Value?.TrimEnd('/'), p, StringComparison.OrdinalIgnoreCase));

    public static void ConfigureAiClient(HttpClient client, IConfiguration config)
    {
        var key = config["AI_SERVICE_API_KEY"];
        if (!string.IsNullOrWhiteSpace(key)) client.DefaultRequestHeaders.Add("X-Service-Key", key);
    }
}
