namespace GNN_EduGuard.Security;

public sealed class WaitingRoomMiddleware(RequestDelegate next)
{
    public const string CookieName = "EduGuard.Admission";

    public async Task InvokeAsync(HttpContext context, WaitingRoomService queue, IConfiguration config, IHostEnvironment environment)
    {
        var logoutPath = context.Request.Path.Value?.TrimEnd('/');
        var logout = HttpMethods.IsPost(context.Request.Method) &&
            (string.Equals(logoutPath, "/Account/Logout", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(logoutPath, "/api/portal/logout", StringComparison.OrdinalIgnoreCase));
        // Session revocation must remain possible after a lease expires; MVC still enforces CSRF.
        if (logout || !config.GetValue("WaitingRoom:Enabled", true))
        {
            await next(context);
            return;
        }
        var request = context.Request;
        var admission = queue.Enter(request.Cookies[CookieName]);
        context.Response.Headers.CacheControl = "no-store";
        if (admission.Token is not null && admission.Token != request.Cookies[CookieName])
            context.Response.Cookies.Append(CookieName, admission.Token, new CookieOptions
            {
                HttpOnly = true, Secure = !environment.IsDevelopment() || request.IsHttps,
                SameSite = SameSiteMode.Lax, IsEssential = true, Path = "/"
            });

        if (request.Path.Equals("/waiting-room/status", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = admission.Full ? 503 : 200;
            context.Response.Headers.RetryAfter = "5";
            await context.Response.WriteAsJsonAsync(new { admission.Admitted, admission.Room, admission.RoomsAhead, admission.Full, roomSize = WaitingRoomService.RoomSize });
            return;
        }
        if (request.Path.Equals("/waiting-room", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(Page);
            return;
        }
        if (admission.Admitted)
        {
            await next(context);
            return;
        }
        context.Response.Headers.RetryAfter = "5";
        if (HttpMethods.IsGet(request.Method) && !request.Path.StartsWithSegments("/api") && request.Headers.Accept.ToString().Contains("text/html"))
        {
            var destination = Uri.EscapeDataString(request.PathBase + request.Path + request.QueryString);
            context.Response.Redirect("/waiting-room?returnUrl=" + destination);
            return;
        }
        context.Response.StatusCode = admission.Full ? 503 : 429;
        await context.Response.WriteAsJsonAsync(new { error = "waiting_room", waitingRoomUrl = "/waiting-room", admission.Room, admission.RoomsAhead, admission.Full });
    }

    private const string Page = """
        <!doctype html><html lang="vi"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Phòng chờ · EduGuard</title><link rel="stylesheet" href="/css/waiting-room.css">
        <main><p>GNN EDUGUARD</p><h1>Đang giữ chỗ cho bạn</h1>
        <p>Mỗi phòng có tối đa 100 phiên. Hệ thống mở lần lượt từng phòng để giữ ổn định.</p>
        <h2 id="room" aria-live="polite">Đang kiểm tra lượt…</h2><p id="status" aria-live="polite">Vui lòng giữ trang này mở.</p>
        <p>Trang tự chuyển khi đến lượt. Nếu đóng trang quá lâu, bạn sẽ cần xếp hàng lại.</p>
        <noscript>Hãy bật JavaScript hoặc tải lại trang để kiểm tra lượt.</noscript></main>
        <script src="/js/waiting-room.js" defer></script></html>
        """;
}
