using System.Text;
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
[PermissionAuthorize(PermissionKeys.Dashboard)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class HomeController(KDContext context) : Controller
{
    private AccessControl Access => HttpContext.RequestServices.GetRequiredService<AccessControl>();
    private async Task<IQueryable<tblBranch>?> ScopeAsync(int? branchId)
    {
        var scope = await Access.BranchesAsync(User);
        if (!await scope.AnyAsync(HttpContext.RequestAborted)) return null;
        if (branchId.HasValue && !await scope.AnyAsync(b => b.IdBranch == branchId.Value, HttpContext.RequestAborted)) return null;
        return branchId.HasValue ? scope.Where(b => b.IdBranch == branchId.Value) : scope;
    }
    public async Task<IActionResult> Index(StatisticsFilter filter)
    {
        try
        {
            if (!await Access.RouteAsync(User, "Home", "Index")) return Forbid();
            var scope = await ScopeAsync(filter.BranchId);
            if (scope == null) return Forbid();
            var branches = await (await Access.BranchesAsync(User)).AsNoTracking().OrderBy(b => b.BranchName)
                .Select(b => new StatisticsRow { Id = b.IdBranch, Label = b.BranchName ?? "Chi nhánh" }).ToListAsync(HttpContext.RequestAborted);
            Normalize(filter);
            if (!ModelState.IsValid) throw new ArgumentException("Bộ lọc ngày hoặc mã chi nhánh không hợp lệ.");
            var service = new RestaurantStatisticsService(context);
            // Preserve existing bookmarks: turn the former all-time financial view into an
            // explicit custom period bounded by recorded payments in this authorized scope.
            if (filter.Range == "tatca")
            {
                var bounds = await service.Paid(scope).GroupBy(x => 1)
                    .Select(g => new { Start = g.Min(x => x.Date), End = g.Max(x => x.Date) }).SingleOrDefaultAsync(HttpContext.RequestAborted);
                filter.Range = "custom";
                filter.StartDate = bounds?.Start.Date ?? StatisticsDateRange.VietnamToday();
                filter.EndDate = bounds?.End.Date ?? filter.StartDate;
            }
            var period = StatisticsDateRange.Resolve(filter, StatisticsDateRange.VietnamToday());
            filter.StartDate = period.Start;
            filter.EndDate = period.EndExclusive.AddDays(-1);
            var model = await service.BuildAsync(scope, filter, period, HttpContext.RequestAborted);
            model.Branches = branches;
            model.CanExport = await Access.RouteAsync(User, "Home", "Export");
            return View(model);
        }
        catch (ArgumentException ex)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return View("ReportError", new RestaurantStatisticsViewModel { Filter = filter, Error = ex.Message });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HttpContext.RequestServices.GetRequiredService<ILogger<HomeController>>().LogError(ex, "Không thể tải báo cáo kinh doanh");
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return View("ReportError", new RestaurantStatisticsViewModel { Filter = filter,
                Error = "Không thể đọc dữ liệu hoặc xác minh phạm vi chi nhánh. Vui lòng thử lại; hệ thống không dùng dữ liệu thay thế." });
        }
    }

    [AcceptVerbs("GET", "POST")]
    [AutoValidateAntiforgeryToken]
    public async Task<IActionResult> Export(StatisticsFilter filter)
    {
        try { return await ExportCoreAsync(filter); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HttpContext.RequestServices.GetRequiredService<ILogger<HomeController>>().LogError(ex, "Không thể xuất báo cáo kinh doanh");
            if (Response.HasStarted) { HttpContext.Abort(); return new EmptyResult(); }
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "Không thể xuất báo cáo. Vui lòng thử lại; không sử dụng file tải dở.");
        }
    }
    private async Task<IActionResult> ExportCoreAsync(StatisticsFilter filter)
    {
        if (!await Access.RouteAsync(User, "Home", "Export")) return Forbid();
        var scope = await ScopeAsync(filter.BranchId);
        if (scope == null) return Forbid();
        Normalize(filter);
        if (!ModelState.IsValid) return BadRequest("Bộ lọc không hợp lệ.");
        StatisticsPeriod period;
        try { period = StatisticsDateRange.Resolve(filter, StatisticsDateRange.VietnamToday()); }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
        var query = new RestaurantStatisticsService(context).DetailQuery(scope, period, filter);
        const int batchSize = 500;
        var rows = await query.Take(batchSize).ToListAsync(HttpContext.RequestAborted);
        Response.ContentType = "text/csv; charset=utf-8";
        Response.Headers.ContentDisposition = $"attachment; filename=KD_Report_{filter.Table}_{period.Start:yyyyMMdd}_{period.EndExclusive.AddDays(-1):yyyyMMdd}.csv";
        await Response.Body.WriteAsync(Encoding.UTF8.GetPreamble(), HttpContext.RequestAborted);
        await using var writer = new StreamWriter(Response.Body, new UTF8Encoding(false), 4096, leaveOpen: true);
        await writer.WriteLineAsync("\"Báo cáo\",\"Từ ngày\",\"Đến ngày\",\"Phạm vi chi nhánh\"");
        await writer.WriteLineAsync($"{Csv(filter.Table)},{Csv(period.Start.ToString("yyyy-MM-dd"))},{Csv(period.EndExclusive.AddDays(-1).ToString("yyyy-MM-dd"))},{Csv(filter.BranchId?.ToString() ?? "Các chi nhánh được phép")}");
        await writer.WriteLineAsync("\"ID\",\"Ngày thanh toán (VN)\",\"Nhãn\",\"IdBranch\",\"Số đơn/dòng\",\"Booking\",\"Số lượng\",\"Doanh thu (món: phân bổ)\",\"Tiền món\",\"Giảm KM\",\"Quy đổi điểm\",\"IdBooking\",\"Giá vốn\",\"Lợi nhuận gộp\",\"Biên LN (%)\",\"Dòng đủ cost\",\"Tổng dòng\",\"Đủ dữ liệu\"");
        var offset = 0;
        while (rows.Count > 0)
        {
            foreach (var row in rows) await writer.WriteLineAsync(string.Join(",", new[] {
                Csv(row.Id), Csv(row.Date?.ToString("yyyy-MM-dd HH:mm:ss")), Csv(row.Label), Csv(row.BranchId),
                Csv(row.Count), Csv(row.Bookings), Csv(row.Quantity), Csv(row.Amount), Csv(filter.Table == "items" ? row.Amount : row.Goods),
                Csv(filter.Table == "items" ? null : row.Promotion), Csv(filter.Table == "items" ? null : row.Redeemed), Csv(row.BookingId),
                Csv(row.Cogs), Csv(row.GrossProfit), Csv(row.GrossMargin), Csv(row.CostedLines), Csv(row.DetailLines), Csv(row.CostComplete ? "Đầy đủ" : "Chưa đủ dữ liệu") }));
            offset += rows.Count;
            if (rows.Count < batchSize) break;
            rows = await query.Skip(offset).Take(batchSize).ToListAsync(HttpContext.RequestAborted);
        }
        await writer.FlushAsync(HttpContext.RequestAborted);
        return new EmptyResult();
    }
    public static string Csv(object? value)
    {
        var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
        if (text.TrimStart().StartsWith('=') || text.TrimStart().StartsWith('+') || text.TrimStart().StartsWith('-') ||
            text.TrimStart().StartsWith('@') || text.StartsWith('\t') || text.StartsWith('\r')) text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
    public static void Normalize(StatisticsFilter filter)
    {
        filter.PageSize = new[] { 10, 25, 50, 100 }.Contains(filter.PageSize) ? filter.PageSize : 25;
        filter.Page = Math.Max(1, filter.Page);
        filter.Table = new[] { "orders", "items", "daily", "branches", "payments" }.Contains(filter.Table) ? filter.Table : "orders";
        filter.Sort = new[] { "date_desc", "amount_desc", "amount_asc", "quantity_desc", "profit_desc", "margin_desc", "name" }.Contains(filter.Sort) ? filter.Sort : "date_desc";
        filter.Search = filter.Search?.Trim();
    }
}
