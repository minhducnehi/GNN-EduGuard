using GNN_EduGuard.Models;
using GNN_EduGuard.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GNN_EduGuard.Controllers
{
    [Authorize]
    public class HomeController : Controller
    {
        private readonly IStudentService _studentService;

        public HomeController(IStudentService studentService)
        {
            _studentService = studentService;
        }

        public async Task<IActionResult> Index([FromServices] InterventionStore interventions)
        {
            if (User.IsInRole("Student"))
            {
                return RedirectToAction("Details", "Students", new { id = User.GetStudentId() });
            }

            var allStudents = await _studentService.GetAllStudentsAsync();
            var dashboardData = await _studentService.GetDashboardDataAsync();

            if (User.IsInRole("Advisor"))
            {
                dashboardData.ApplyStudentScope(User.FilterByRoleScope(allStudents), interventions);
                ViewBag.AvailableClasses = User.GetAssignedClasses().OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            else
            {
                ViewBag.AvailableClasses = UserAccountStore.GetAllClasses(allStudents);
            }

            return View(dashboardData);
        }

        public IActionResult Privacy()
        {
            return View();
        }
    }
}
