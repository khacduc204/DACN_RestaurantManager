using System.ComponentModel.DataAnnotations;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize]
[PermissionAuthorize(PermissionKeys.PromotionManagement)]
public sealed class PromotionController(KDContext db, PromotionCatalogService catalog) : Controller
{
    public override async Task OnActionExecutionAsync(Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext context,
        Microsoft.AspNetCore.Mvc.Filters.ActionExecutionDelegate next)
    {
        if (!(await PromotionSchema.ReadAsync(db)).Ready)
        {
            context.Result = new ViewResult { ViewName = "Unavailable", ViewData = ViewData, TempData = TempData, StatusCode = 503 };
            return;
        }
        await next();
    }
    public async Task<IActionResult> Index(string? search, string status = "all", int page = 1)
    {
        var now = DateTime.UtcNow;
        var query = db.tblPromotion.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search)) { search = search.Trim(); query = query.Where(p => p.Code.Contains(search) || p.Name.Contains(search)); }
        query = status switch {
            "active" => query.Where(p => p.IsActive && p.StartAtUtc <= now && p.EndAtUtc > now),
            "upcoming" => query.Where(p => p.IsActive && p.StartAtUtc > now),
            "expired" => query.Where(p => p.IsActive && p.EndAtUtc <= now),
            "disabled" => query.Where(p => !p.IsActive), _ => query };
        var count = await query.CountAsync(); var pages = Math.Max(1, (count + 19) / 20); page = Math.Clamp(page, 1, pages);
        return View(new PromotionListViewModel { Items = await query.Include(p => p.Branches).ThenInclude(b => b.Branch)
            .OrderByDescending(p => p.CreatedAtUtc).ThenBy(p => p.IdPromotion).Skip((page - 1) * 20).Take(20).ToListAsync(),
            Search = search, Status = status, Page = page, TotalPages = pages, TotalCount = count });
    }
    public async Task<IActionResult> Details(int id)
    {
        var p = await db.tblPromotion.AsNoTracking().Include(p => p.Branches).ThenInclude(b => b.Branch).SingleOrDefaultAsync(p => p.IdPromotion == id);
        if (p != null)
        {
            var summary = await new PromotionUsageService(db, HttpContext.RequestServices.GetRequiredService<MomoSettlementService>()).SummaryAsync(id);
            ViewBag.TotalOccupied = summary.Occupied;
            ViewBag.TotalRemaining = summary.Remaining;
            ViewBag.UsageRedeemed = await db.tblPromotionUsage.CountAsync(u => u.IdPromotion == id && u.State == PromotionUsageState.Redeemed);
            ViewBag.UsageReserved = await db.tblPromotionUsage.CountAsync(u => u.IdPromotion == id && u.State == PromotionUsageState.Reserved);
            ViewBag.UsageReleased = await db.tblPromotionUsage.CountAsync(u => u.IdPromotion == id && u.State == PromotionUsageState.Released);
            ViewBag.LegacySnapshots = await db.tblOrderPromotion.CountAsync(s => s.IdPromotion == id && !db.tblPromotionUsage.Any(u => u.IdOrder == s.IdOrder && u.IdPromotion == id));
        }
        if (p == null) return NotFound();
        ViewBag.UsageCount = await db.tblOrderPromotion.CountAsync(o => o.IdPromotion == id);
        return View(p);
    }
    public async Task<IActionResult> Create() => View("Form", await Options(new PromotionFormModel()));
    public async Task<IActionResult> Edit(int id)
    {
        var p = await db.tblPromotion.AsNoTracking().Include(p => p.Branches).SingleOrDefaultAsync(p => p.IdPromotion == id);
        if (p == null) return NotFound();
        return View("Form", await Options(new PromotionFormModel { Id = id, Code = p.Code, Name = p.Name, Description = p.Description,
            ProductScope=p.ProductScope, OrderTypeScope=p.OrderTypeScope, DiscountType = p.DiscountType, PercentValue = p.PercentValue, FixedAmount = p.FixedAmount, MinOrderAmount = p.MinOrderAmount,
            MaxDiscountAmount = p.MaxDiscountAmount, ApplyToAllBranches = p.ApplyToAllBranches, BranchIds = p.Branches.Select(b => b.IdBranch).ToList(),
            MaxUsesPerCustomer = p.MaxUsesPerCustomer,
            MaxTotalUses = p.MaxTotalUses,
            IsActive = p.IsActive, StartLocal = PromotionCatalogService.ToLocal(p.StartAtUtc), EndLocal = PromotionCatalogService.ToLocal(p.EndAtUtc),
            RowVersion = Convert.ToBase64String(p.RowVersion), HasUsage = await db.tblOrderPromotion.AnyAsync(o => o.IdPromotion == id) }));
    }
    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Create(PromotionFormModel form) { form.Id = 0; return Save(form); }
    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Edit(int id, PromotionFormModel form) => id != form.Id ? Task.FromResult<IActionResult>(BadRequest()) : Save(form);
    private async Task<IActionResult> Save(PromotionFormModel form)
    {
        if (ModelState.IsValid)
        {
            try { var id = await catalog.SaveAsync(form); TempData["PromotionSuccess"] = "Đã lưu chương trình khuyến mãi."; return RedirectToAction(nameof(Details), new { id }); }
            catch (Exception ex) when (ex is OrderValueException or ValidationException) { ModelState.AddModelError("", ex.Message); }
            catch (DbUpdateConcurrencyException) { ModelState.AddModelError("", "Dữ liệu đã thay đổi. Tải lại trang trước khi sửa tiếp."); }
            catch (DbUpdateException) { ModelState.AddModelError("", "Không lưu được. Kiểm tra mã trùng, phạm vi và dữ liệu; tải lại trước khi thử lại."); }
        }
        return View("Form", await Options(form));
    }
    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> ToggleStatus(int id, bool active, string? rowVersion) => Mutate(id, () => catalog.SetActiveAsync(id, active, rowVersion));
    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Delete(int id, string? rowVersion) => Mutate(id, () => catalog.DeleteUnusedAsync(id, rowVersion));
    private async Task<IActionResult> Mutate(int id, Func<Task> action)
    {
        try { await action(); TempData["PromotionSuccess"] = "Đã cập nhật chương trình."; }
        catch (OrderValueException ex) { TempData["PromotionError"] = ex.Message; }
        catch (DbUpdateException) { TempData["PromotionError"] = "Dữ liệu đã thay đổi hoặc đang được sử dụng. Vui lòng tải lại."; }
        return RedirectToAction(nameof(Index));
    }
    private async Task<PromotionFormModel> Options(PromotionFormModel form)
    {
        form.BranchOptions = await db.tblBranch.AsNoTracking().OrderBy(b => b.BranchName).ToListAsync();
        form.HasUsage = form.Id > 0 && await db.tblOrderPromotion.AnyAsync(o => o.IdPromotion == form.Id);
        return form;
    }
}
