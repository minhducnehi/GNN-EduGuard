using System.Security.Claims;
using GNN_EduGuard.Services;
using GNN_EduGuard.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GNN_EduGuard.Controllers
{
    public class AccountController : Controller
    {
        [Authorize(Roles = "Admin"), HttpGet]
        public IActionResult Credentials() => View();

        [Authorize(Roles = "Admin"), HttpPost, ValidateAntiForgeryToken]
        public IActionResult Credentials(string username, string password)
        {
            if (string.IsNullOrWhiteSpace(username) || username.Length > 80)
                ModelState.AddModelError("", "Tên tài khoản không hợp lệ.");
            else
            {
                try
                {
                    UserAccountStore.SetPassword(username, password);
                    TempData["SuccessMessage"] = "Đã cập nhật mật khẩu. Các phiên đăng nhập cũ của tài khoản này sẽ hết hiệu lực.";
                    return RedirectToAction(nameof(Credentials));
                }
                catch (InvalidDataException ex) { ModelState.AddModelError("", ex.Message); }
            }
            return View();
        }

        [Authorize, HttpGet]
        public IActionResult ChangePassword() => View();

        [Authorize, HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> ChangePassword(string currentPassword, string newPassword, string confirmPassword)
        {
            var username = User.FindFirst("Username")?.Value;
            if (string.IsNullOrWhiteSpace(username))
                return RedirectToAction(nameof(Login));

            if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
            {
                ModelState.AddModelError("", "Mật khẩu xác nhận không khớp.");
                return View();
            }

            try
            {
                var updated = UserAccountStore.ChangeOwnPassword(username, currentPassword, newPassword);
                await SignInAccountAsync(updated);
                TempData["SuccessMessage"] = "Đã đổi mật khẩu thành công. Các phiên đăng nhập cũ trên thiết bị khác sẽ hết hiệu lực.";
                if (updated.Role == "Student")
                {
                    return RedirectToAction("Details", "Students", new { id = updated.StudentId });
                }
                return RedirectToAction(nameof(ChangePassword));
            }
            catch (InvalidDataException ex)
            {
                ModelState.AddModelError("", ex.Message);
                return View();
            }
        }

        private async Task SignInAccountAsync(AppUserAccount account)
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.Name, account.DisplayName),
                new(ClaimTypes.Email, account.Email),
                new(ClaimTypes.Role, account.Role),
                new("Username", account.Username),
                new("CredentialVersion", UserAccountStore.CredentialVersion(account.Username)),
                new("StudentId", account.StudentId.ToString()),
                new("AssignedClasses", string.Join(",", account.AssignedClasses))
            };

            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            var principal = new ClaimsPrincipal(identity);

            await HttpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                principal,
                new AuthenticationProperties { IsPersistent = true });
        }

        [AllowAnonymous, HttpGet]
        public IActionResult WarningReply() => View();

        [AllowAnonymous, HttpPost, ValidateAntiForgeryToken]
        public IActionResult WarningReply(string code, string commitment, [FromServices] InterventionStore store)
        {
            if (string.IsNullOrWhiteSpace(code) || code.Trim().Length != 32 ||
                string.IsNullOrWhiteSpace(commitment) || commitment.Length > 2000 ||
                !store.RespondByCode(code, commitment))
            {
                ModelState.AddModelError("", "Kiểm tra mã trong email mới nhất và nhập cam kết tối đa 2.000 ký tự. Mã chỉ dùng được một lần trước khi hệ thống đánh giá lại.");
                return View();
            }
            TempData["WarningReplyReceived"] = true;
            return RedirectToAction(nameof(WarningReply));
        }

        [AllowAnonymous]
        [HttpGet]
        public IActionResult Login(string? returnUrl = null)
        {
            if (User.Identity?.IsAuthenticated == true)
            {
                if (User.IsInRole("Student"))
                {
                    return RedirectToAction("Details", "Students", new { id = User.GetStudentId() });
                }
                return RedirectToAction("Index", "Home");
            }

            ViewBag.ReturnUrl = returnUrl;
            return View();
        }

        [AllowAnonymous]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(string username, string password, string? returnUrl = null)
        {
            var account = UserAccountStore.Authenticate(username, password);
            if (account == null)
            {
                ViewBag.ReturnUrl = returnUrl;
                ViewBag.LoginError = "Tên đăng nhập hoặc mật khẩu không đúng. Vui lòng kiểm tra lại.";
                return View();
            }

            await SignInAccountAsync(account);

            var isUsingDefaultStudentPassword = account.Role == "Student" &&
                string.Equals(password, account.Username, StringComparison.OrdinalIgnoreCase);

            TempData["SuccessMessage"] = account.Role switch
            {
                "Admin" => $"Đăng nhập thành công với quyền Quản trị viên (Admin): {account.DisplayName}.",
                "Advisor" => $"Đăng nhập thành công với quyền Giáo viên: {account.DisplayName} (Lớp phụ trách: {string.Join(", ", account.AssignedClasses)}).",
                _ when isUsingDefaultStudentPassword => $"Xin chào {account.DisplayName}! Bạn đang dùng mật khẩu mặc định (MSSV), vui lòng vào mục Đổi mật khẩu để bảo vệ tài khoản.",
                _ => $"Xin chào {account.DisplayName}! Bạn đang xem hồ sơ học tập cá nhân."
            };

            if (account.Role == "Student")
            {
                return RedirectToAction("Details", "Students", new { id = account.StudentId });
            }

            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return Redirect(returnUrl);
            }

            return RedirectToAction("Index", "Home");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            HttpContext.RequestServices.GetRequiredService<WaitingRoomService>()
                .Release(Request.Cookies[WaitingRoomMiddleware.CookieName]);
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            TempData["SuccessMessage"] = "Bạn đã đăng xuất khỏi hệ thống GNN-EduGuard.";
            return RedirectToAction(nameof(Login));
        }

        [AllowAnonymous]
        [HttpGet]
        public IActionResult AccessDenied()
        {
            if (User.Identity?.IsAuthenticated != true)
            {
                return RedirectToAction(nameof(Login));
            }

            if (User.IsInRole("Student"))
            {
                TempData["ErrorMessage"] = "Sinh viên chỉ được phép xem các chỉ số học tập và chuyên cần của chính mình.";
                return RedirectToAction("Details", "Students", new { id = User.GetStudentId() });
            }

            TempData["ErrorMessage"] = "Tài khoản hiện tại không có quyền truy cập chức năng hoặc lớp học này.";
            return RedirectToAction("Index", "Home");
        }
    }
}
