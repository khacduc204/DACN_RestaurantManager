using System.Diagnostics;
using KD_Restaurant.Models;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using KD_Restaurant.Options;

namespace KD_Restaurant.Controllers
{
    public class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;
        private readonly KDContext _context;

        public HomeController(KDContext context, ILogger<HomeController> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task<IActionResult> Index([FromServices] Services.CustomerPresentationService presentation)
        {
            return View(await presentation.HomeAsync());
        }

        // /Cart shares the application's existing serialized cart/session middleware.
        [HttpPost("/Cart/SelectDisplayBranch"), ValidateAntiForgeryToken]
        public async Task<IActionResult> SelectDisplayBranch(int branchId)
        {
            if (!ModelState.IsValid || branchId <= 0) return BadRequest(new { message = "Chi nhánh không hợp lệ." });
            try
            {
                var branch = await new Services.HomeBranchSelection(_context).SelectAsync(HttpContext.Session, branchId);
                await HttpContext.Session.CommitAsync(HttpContext.RequestAborted);
                return Json(new { success = true, branchId = branch.IdBranch, name = branch.BranchName, phone = branch.PhoneNumber });
            }
            catch (Utilities.OrderValueException e) { return BadRequest(new { success = false, message = e.Message }); }
        }

        [HttpGet]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Weather([FromServices] Services.HomeWeatherClient weather,
            [FromServices] IOptions<HomeWeatherOptions> settings, int? branchId, CancellationToken ct)
        {
            if (!ModelState.IsValid || branchId is <= 0)
                return BadRequest(new { message = "Chi nhánh thời tiết không hợp lệ." });
            var branches = await _context.tblBranch.AsNoTracking().Where(b => b.IsActive)
                .OrderBy(b => b.IdBranch).Select(b => new { b.IdBranch, b.BranchName, b.PhoneNumber,b.Latitude,b.Longitude }).ToListAsync(ct);
            var session = HttpContext?.Features.Get<Microsoft.AspNetCore.Http.Features.ISessionFeature>()?.Session;
            var preferred = Services.HomeBranchSelection.Preferred(session) ?? settings.Value.DefaultBranchId;
            var branch = branchId.HasValue ? branches.FirstOrDefault(b => b.IdBranch == branchId.Value)
                : branches.FirstOrDefault(b => b.IdBranch == preferred) ?? branches.FirstOrDefault();
            if (branch == null)
                return NotFound(new { message = "Chi nhánh không tồn tại hoặc đã ngừng hoạt động." });
            var info = await _context.tblRestaurantInfo.AsNoTracking().OrderBy(r => r.Id).FirstOrDefaultAsync(ct);
            var reading = await weather.ReadAsync(branch.IdBranch, branch.BranchName ?? $"Chi nhánh #{branch.IdBranch}", ct,branch.Latitude,branch.Longitude);
            return Json(reading with { Phone = branch.PhoneNumber ?? info?.Hotline1,
                OpenTime = info?.OpenTime?.ToString(@"hh\:mm"), CloseTime = info?.CloseTime?.ToString(@"hh\:mm"), OpeningDays = info?.OpeningDay });
        }

        public IActionResult Privacy()
        {
            return View();
        }
        public IActionResult Menu()
        {
            return RedirectToAction(nameof(MenuController.Index), "Menu");
        }

        public async Task<IActionResult> StoreLocator([FromServices] IOptions<HomeWeatherOptions> locations, CancellationToken ct)
        {
            var branches = await _context.tblBranch
                .AsNoTracking()
                .Where(b => b.IsActive)
                .OrderBy(b => b.BranchName)
                .Select(b => new StoreBranchViewModel
                {
                    Id = b.IdBranch,
                    Name = string.IsNullOrWhiteSpace(b.BranchName) ? $"Chi nhánh #{b.IdBranch}" : b.BranchName!,
                    Address = b.Address ?? "Đang cập nhật",
                    Phone = b.PhoneNumber,
                    Description = b.Description,
                    Latitude=b.Latitude,Longitude=b.Longitude
                })
                .ToListAsync(ct);

            var info=await _context.tblRestaurantInfo.AsNoTracking().OrderBy(r=>r.Id).FirstOrDefaultAsync(ct);
            return View(StoreLocatorViewModel.Create(branches, locations.Value, info));
        }

        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }

        
    }
}
