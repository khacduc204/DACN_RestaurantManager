using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Areas.Admin.Controllers;
[Area("Admin"), Authorize]
public sealed class PaymentDeskController(KDContext db, AccessControl access, PaymentDemoGate gate,
    TenderPaymentService payments, TimeProvider clock, MomoSettlementService settlement) : Controller
{
    public async Task<IActionResult> Index(int orderId)
    {
        if (!gate.Allows(db)) return NotFound();
        if (!await access.RouteAsync(User, "PaymentDesk", "Index")) return Forbid();
        var branches = await access.BranchesAsync(User);
        var order = await db.tblOrder.AsNoTracking().Include(o => o.Booking).Include(o => o.tblOrder_detail)
            .SingleOrDefaultAsync(o => o.IdOrder == orderId && branches.Any(b => b.IdBranch == o.Booking.IdBranch));
        if (order == null) return NotFound();
        var ready = await TenderStore.AvailableAsync(db);
        var readiness = BookingOrderGuards.GetOrderReadiness((await BookingFinancialEvidence.ReadAsync(db, settlement, order.Booking, [order]))[orderId]);
        var model = new PaymentDeskViewModel { OrderId = orderId, Ready = ready, Goods = order.TotalAmount ?? 0,
            Promotion = order.PromotionDiscountAmount, Redeem = order.RedeemAmount ?? 0, Payable = order.PayableAmount,
            Paid = readiness == OrderReadiness.Paid, ReviewRequired = readiness is OrderReadiness.Unknown or OrderReadiness.PaymentReceived or OrderReadiness.NeedsReview || MomoSettlementService.IsClosed(order),
            NowUtc = clock.GetUtcNow().UtcDateTime, CanAdjust = await access.RouteAsync(User, "PaymentDesk", "Adjust") };
        if (ready)
        {
            model.Payments = await db.PaymentTenders.AsNoTracking().Where(p => p.IdOrder == orderId).OrderBy(p => p.CreatedAtUtc).ToListAsync();
            model.Adjustments = await db.PaymentMethodAdjustments.AsNoTracking().Where(p => p.IdOrder == orderId).OrderBy(p => p.CreatedAtUtc).ToListAsync();
        }
        return View(model);
    }
    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Collect(int orderId, int cash, int atm, Guid requestKey) => Run(orderId, () => payments.CollectAsync(User, orderId, cash, atm, requestKey));
    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Resolve(int orderId, Guid paymentId) => Run(orderId, () => payments.ResolveAsync(User, orderId, paymentId));
    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Adjust(int orderId, Guid paymentId, TenderMethod method, int revision, Guid requestKey, string reason, string? evidence) =>
        Run(orderId, () => payments.AdjustAsync(User, orderId, paymentId, method, revision, requestKey, reason, evidence));
    private async Task<IActionResult> Run(int orderId, Func<Task> action)
    {
        if (!gate.Allows(db)) return NotFound();
        if (!ModelState.IsValid) return BadRequest();
        try { await action(); TempData["TenderNotice"] = "Đã ghi nhận thao tác mô phỏng. Không có giao dịch ngân hàng thật."; return RedirectToAction(nameof(Index), new { orderId }); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (Exception ex) when (ex is OrderValueException or PromotionSchemaUnavailableException)
        { TempData["TenderError"] = ex.Message; return RedirectToAction(nameof(Index), new { orderId }); }
        catch (Exception ex) when (ex is DbUpdateException or System.Data.Common.DbException or InvalidOperationException)
        { return StatusCode(503, "Không xác nhận được kết quả. Hãy tải lại lịch sử trước khi thu thêm hoặc gửi lại."); }
    }
}
