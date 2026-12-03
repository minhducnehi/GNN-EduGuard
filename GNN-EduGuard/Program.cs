using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using GNN_EduGuard.Data;
using GNN_EduGuard.Services;
using GNN_EduGuard.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.WebEncoders;

namespace GNN_EduGuard
{
    public class Program
    {
        private static void LoadDotEnv()
        {
            var candidatePaths = new[]
            {
                Path.Combine(Directory.GetCurrentDirectory(), ".env"),
                Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", ".env"))
            };

            foreach (var envPath in candidatePaths)
            {
                if (!File.Exists(envPath)) continue;
                foreach (var rawLine in File.ReadAllLines(envPath))
                {
                    var line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith('#')) continue;
                    var sepIdx = line.IndexOf('=');
                    if (sepIdx <= 0) continue;
                    var key = line[..sepIdx].Trim();
                    var val = line[(sepIdx + 1)..].Trim();
                    if (Environment.GetEnvironmentVariable(key) == null)
                        Environment.SetEnvironmentVariable(key, val);
                }
                break;
            }
        }

        public static async Task Main(string[] args)
        {
            // Cho phép Npgsql đọc/ghi trực tiếp DateTime local vào cột TIMESTAMP WITHOUT TIME ZONE trên Supabase
            AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

            // 0. Nạp biến môi trường từ file .env (ẩn mật khẩu khỏi appsettings.json)
            LoadDotEnv();

            var builder = WebApplication.CreateBuilder(args);
            builder.Configuration.AddEnvironmentVariables();
            builder.AddWebSecurity();

            bool isE2eTest = string.Equals(builder.Configuration["Attendance:Term"], "e2e_test_term", StringComparison.OrdinalIgnoreCase);
            if (isE2eTest && !builder.Environment.IsDevelopment())
                throw new InvalidOperationException("E2E schema/cleanup is only available in Development.");
            ApplicationDbContext.ActiveSchema = isE2eTest ? "eduguard_e2e_test" : "public";

            // 1. Cấu hình kết nối Supabase PostgreSQL (thông qua IDbContextFactory an toàn đa luồng)
            var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                connectionString = builder.Configuration.GetConnectionString("SupabaseDirect");
            }
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException("Chưa cấu hình chuỗi kết nối Supabase PostgreSQL (ConnectionStrings__DefaultConnection).");
            }

            if (!builder.Environment.IsDevelopment() &&
                new Npgsql.NpgsqlConnectionStringBuilder(connectionString).SslMode != Npgsql.SslMode.VerifyFull)
                throw new InvalidOperationException("Production requires PostgreSQL SSL Mode=VerifyFull and a trusted server certificate.");

            builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
            {
                options.UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure(maxRetryCount: 3));
                options.ReplaceService<IModelCacheKeyFactory, SchemaModelCacheKeyFactory>();
            });
            builder.Services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>().CreateDbContext());

            // 2. Cấu hình Xác thực & Phân quyền theo Vai trò (RBAC: Admin, Advisor, Student)
            builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(options =>
                {
                    options.LoginPath = "/Account/Login";
                    options.AccessDeniedPath = "/Account/AccessDenied";
                    options.ExpireTimeSpan = TimeSpan.FromHours(8);
                    options.Cookie.HttpOnly = true;
                    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                    options.Cookie.SameSite = SameSiteMode.Lax;
                    options.SlidingExpiration = false;
                    options.Events.OnValidatePrincipal = async ctx =>
                    {
                        if (!UserAccountStore.IsCurrentPrincipal(ctx.Principal))
                        {
                            ctx.RejectPrincipal();
                            await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                        }
                    };
                    options.Events.OnRedirectToLogin = ctx =>
                    {
                        if (ctx.Request.Path.StartsWithSegments("/api"))
                        {
                            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            return Task.CompletedTask;
                        }
                        ctx.Response.Redirect(ctx.RedirectUri);
                        return Task.CompletedTask;
                    };
                    options.Events.OnRedirectToAccessDenied = ctx =>
                    {
                        if (ctx.Request.Path.StartsWithSegments("/api"))
                        {
                            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                            return Task.CompletedTask;
                        }
                        ctx.Response.Redirect(ctx.RedirectUri);
                        return Task.CompletedTask;
                    };
                });
            builder.Services.AddAuthorization(options => options.FallbackPolicy =
                new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

            // 3. Đăng ký dịch vụ MVC, API Controllers và nén phản hồi (Brotli/Gzip)
            builder.Services.AddResponseCompression(options =>
            {
                options.EnableForHttps = false;
                options.Providers.Add<BrotliCompressionProvider>();
                options.Providers.Add<GzipCompressionProvider>();
            });
            builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
            builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
            builder.Services.Configure<WebEncoderOptions>(o =>
                o.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));
            builder.Services.AddControllersWithViews(o => o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));

            // 4. Đăng ký Service tầng dữ liệu Supabase PostgreSQL & suy luận AI (Async HttpClient kết nối FastAPI Python)
            builder.Services.AddHttpClient<IStudentService, GnnAiClientService>(client => WebSecurity.ConfigureAiClient(client, builder.Configuration));
            builder.Services.AddSingleton<MockStudentService>();
            builder.Services.AddSingleton<InterventionStore>();
            builder.Services.AddSingleton<WeeklyAttendanceStore>();
            builder.Services.AddSingleton<AssignmentGradeStore>();
            builder.Services.AddSingleton<IEmailService, GmailSmtpEmailService>();
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<WarningMonitor>();
            builder.Services.AddHostedService<WarningMonitorWorker>();
            builder.Services.AddHttpClient("AiEngine", client =>
            {
                var baseUrl = Environment.GetEnvironmentVariable("AI_SERVICE_URL")
                              ?? builder.Configuration["AiService:BaseUrl"]
                              ?? "http://127.0.0.1:8000";
                client.BaseAddress = new Uri(baseUrl);
                client.Timeout = TimeSpan.FromSeconds(90);
                WebSecurity.ConfigureAiClient(client, builder.Configuration);
            });

            // 5. Đăng ký OpenAPI / Swagger
            builder.Services.AddOpenApi();

            var app = builder.Build();

            // 6. Khởi tạo bảng & đồng bộ dữ liệu lên Supabase PostgreSQL trước khi nhận request
            var dbFactory = app.Services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>();
            await DatabaseInitializer.InitializeAsync(dbFactory, app.Environment.ContentRootPath, isE2eTest, app.Logger,
                allowDemoAccounts: app.Environment.IsDevelopment(), configuration: app.Configuration);
            UserAccountStore.Configure(dbFactory, allowDemoPasswords: app.Environment.IsDevelopment());
            _ = app.Services.GetRequiredService<MockStudentService>();

            if (isE2eTest)
            {
                app.MapPost("/api/e2e/cleanup", async (IDbContextFactory<ApplicationDbContext> factory) =>
                {
                    await DatabaseInitializer.DropTestSchemaAsync(factory);
                    return Results.Ok(new { dropped = true });
                });

                app.Lifetime.ApplicationStopped.Register(() =>
                {
                    try { DatabaseInitializer.DropTestSchemaAsync(dbFactory).GetAwaiter().GetResult(); }
                    catch { /* ignore cleanup failure on shutdown */ }
                });
            }

            // Cấu hình HTTP request pipeline
            if (app.Environment.IsDevelopment())
            {
                app.MapOpenApi();
            }

            app.UseForwardedHeaders();
            if (!app.Environment.IsDevelopment())
            {
                app.UseExceptionHandler(error => error.Run(async context =>
                {
                    context.Response.StatusCode = 500;
                    await context.Response.WriteAsJsonAsync(new { error = "server_error", traceId = context.TraceIdentifier });
                }));
                app.UseHsts();
            }
            app.Use(async (context, next) =>
            {
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["X-Frame-Options"] = "DENY";
                context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
                context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
                context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'self' 'unsafe-inline' https://cdn.jsdelivr.net; style-src 'self' 'unsafe-inline' https://cdn.jsdelivr.net https://fonts.googleapis.com; font-src 'self' https://fonts.gstatic.com; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; object-src 'none'";
                await next();
            });
            app.UseResponseCompression();
            app.UseHttpsRedirection();
            app.UseStaticFiles(new StaticFileOptions
            {
                OnPrepareResponse = ctx =>
                {
                    ctx.Context.Response.Headers.CacheControl = "public, max-age=604800";
                }
            });

            app.UseRouting();
            app.UseRateLimiter();
            app.UseMiddleware<WaitingRoomMiddleware>();
            app.UseAuthentication();
            app.UseAuthorization();

            app.MapControllerRoute(
                name: "default",
                pattern: "{controller=Home}/{action=Index}/{id?}");

            app.MapControllers();

            await app.RunAsync();
        }
    }
}
