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
[PermissionAuthorize(PermissionKeys.OrderManagement)]
public class MomoPaymentsController(KDContext context, MomoSettlementService settlement) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        if (!await settlement.PaymentStoreAvailableAsync()) return View(new MomoReconciliationViewModel());
        var allowedBranchIds = await BookingBranchAccess.ReadableBranches(context,
            HttpContext.RequestServices.GetRequiredService<IConfiguration>(), User, PermissionKeys.OrderManagement)
            .Select(b => b.IdBranch).ToListAsync();
        var query = context.tblMomoPayment.AsNoTracking().Where(p => p.Order.Booking != null &&
            p.Order.Booking.IdBranch.HasValue && allowedBranchIds.Contains(p.Order.Booking.IdBranch.Value) &&
            (p.State != MomoPaymentState.Succeeded && (p.State != MomoPaymentState.Failed || p.TransId.HasValue) ||
             p.State == MomoPaymentState.Succeeded && p.Order.PaymentTime == null));
        var total = await query.CountAsync();
        var payments = await query.OrderBy(p => p.CreatedAt).Take(100).Select(p => new MomoReconciliationRow
        {
            Id = p.Id, OrderId = p.IdOrder, Amount = p.Amount, RedeemPoints = p.RedeemPoints, CreatedAt = p.CreatedAt,
            Status = p.State == MomoPaymentState.Pending && p.TransId == null ? "Chờ xác nhận" :
                p.State == MomoPaymentState.PaymentReceived ? "Đã nhận tiền, chờ ghi nhận" :
                p.State == MomoPaymentState.NeedsReview ? "Đã nhận tiền, cần kiểm tra nghiệp vụ" : "Dữ liệu giao dịch cần đối soát"
        }).ToListAsync();
        return View(new MomoReconciliationViewModel { Available = true, Total = total, Payments = payments });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reconcile(long id)
    {
        if (!await settlement.PaymentStoreAvailableAsync()) return Conflict();
        var target = await context.tblMomoPayment.AsNoTracking().Where(p => p.Id == id)
            .Select(p => new { Branch = p.Order.Booking == null ? null : p.Order.Booking.Branch }).SingleOrDefaultAsync();
        if (target == null) return NotFound();
        if (!await CanReconcileAsync(target.Branch)) return Forbid();
        try
        {
            if (!await settlement.ReconcileAsync(id))
                TempData["ReconcileMessage"] = "Chưa xác minh được kết quả. Không tự giải phóng giao dịch hoặc thu thêm tiền.";
            else
            {
                var payment = await context.tblMomoPayment.AsNoTracking().SingleAsync(p => p.Id == id);
                TempData["ReconcileMessage"] = payment.State == MomoPaymentState.NeedsReview
                    ? "Đã có bằng chứng thu tiền; cần kiểm tra điểm, trạng thái và số tiền đơn. Không thu thêm."
                    : "Đã kiểm tra trạng thái giao dịch.";
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException or DbUpdateException)
        {
            TempData["ReconcileMessage"] = "Đối soát chưa hoàn tất. Vui lòng kiểm tra lại; không thu thêm tiền khi chưa rõ kết quả.";
        }
        return RedirectToAction(nameof(Index));
    }

    private async Task<bool> CanReconcileAsync(tblBranch? branch) =>
        await BookingBranchAccess.GetAuthorizedUserIdAsync(context,
            HttpContext.RequestServices.GetRequiredService<IConfiguration>(), User, branch,
            BookingBranchOperation.ReconcilePayment) != null;
}
