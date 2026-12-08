using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KD_Restaurant.Areas.Admin.Controllers;

[Area("Admin"),Authorize]
public sealed class VnpayTransactionsController(KDContext db,AccessControl access,VnpayPaymentService payments,VnpayRefundService refunds,
    IOptions<VnpayOptions> options,IOptions<PaymentLedgerOptions> ledger):Controller
{
    // Read-only management remains accessible while the merchant config is being entered locally.
    private bool Enabled=>ledger.Value.Enabled&&options.Value.Environment=="Sandbox";
    private async Task<IQueryable<VnpayPayment>> Scoped(string action)
    {
        if(!Enabled||!await access.RouteAsync(User,"VnpayTransactions",action))throw new UnauthorizedAccessException();
        await VnpayStore.RequireAsync(db);var branches=await access.BranchesAsync(User);
        return from v in db.VnpayPayments.AsNoTracking() join o in db.tblOrder on v.IdOrder equals o.IdOrder
            where branches.Any(b=>b.IdBranch==(o.OrderType==OrderType.Delivery?o.Delivery!.IdBranch:o.Booking.IdBranch)) select v;
    }
    public async Task<IActionResult> Index(string? search,VnpayState? state,DateTime? from,DateTime? to,int page=1)
    {
        if(!Enabled)return NotFound();if(!ModelState.IsValid||page<1||page>100000||search?.Length>100||state.HasValue&&!Enum.IsDefined(state.Value)||from>to)return BadRequest();
        try
        {
            var q=await Scoped(nameof(Index));search=search?.Trim();
            if(!string.IsNullOrEmpty(search)){var isOrder=int.TryParse(search,out var orderId);q=q.Where(v=>v.TxnRef.Contains(search)||(v.TransactionNo!=null&&v.TransactionNo.Contains(search))||isOrder&&v.IdOrder==orderId);}
            if(state.HasValue)q=q.Where(v=>v.State==state.Value);if(from.HasValue)q=q.Where(v=>v.CreatedAtUtc>=from.Value.Date.AddHours(-7));
            if(to.HasValue&&to.Value.Date<DateTime.MaxValue.Date)q=q.Where(v=>v.CreatedAtUtc<to.Value.Date.AddDays(1).AddHours(-7));
            var count=await q.CountAsync();var rows=await q.OrderByDescending(v=>v.CreatedAtUtc).ThenBy(v=>v.Id).Skip((page-1)*20).Take(20).ToListAsync();
            var ready=await VnpayRefundStore.AvailableAsync(db);var ids=rows.Select(v=>v.IdOrder).ToArray();
            var names=await db.tblOrder.Where(o=>ids.Contains(o.IdOrder)).Select(o=>new{o.IdOrder,Customer=o.Customer==null?"Khách":o.Customer.FullName,Branch=o.OrderType==OrderType.Delivery?o.Delivery!.Branch.BranchName:o.Booking.Branch.BranchName}).ToListAsync();
            var pids=rows.Select(v=>v.Id).ToArray();var requests=ready?await db.VnpayRefunds.AsNoTracking().Where(r=>pids.Contains(r.VnpayPaymentId)).ToListAsync():[];
            var receiptIds=rows.Select(v=>v.OrderPaymentId).ToArray();var receipts=await db.OrderPayments.AsNoTracking().Where(p=>receiptIds.Contains(p.Id)).ToListAsync();
            var display=rows.Select(v=>{var verified=v.State==VnpayState.Succeeded&&receipts.Any(p=>p.Id==v.OrderPaymentId&&VnpayStore.Matches(p,v));return new VnpayAdminRow(v,names.Single(n=>n.IdOrder==v.IdOrder).Customer??"Khách",names.Single(n=>n.IdOrder==v.IdOrder).Branch??"",ready&&verified?VnpayRefundBalance.Calculate(v.Amount,requests.Where(r=>r.VnpayPaymentId==v.Id)):null,verified);}).ToArray();
            return View(new VnpayAdminList(display,page,Math.Max(1,(count+19)/20),search,state,from,to,ready));
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception e)when(e is InvalidOperationException or System.Data.Common.DbException){return StatusCode(503,"Chưa xác minh được giao dịch/schema; không dùng dữ liệu thay thế.");}
    }
    public async Task<IActionResult> Details(Guid id)
    {
        if(!Enabled)return NotFound();
        try
        {
            var p=await(await Scoped(nameof(Details))).SingleOrDefaultAsync(v=>v.Id==id);if(p==null)return NotFound();
            var o=await db.tblOrder.AsNoTracking().Include(o=>o.Booking).ThenInclude(b=>b.Branch).Include(o=>o.Delivery).ThenInclude(d=>d!.Branch).Include(o=>o.Customer).SingleAsync(o=>o.IdOrder==p.IdOrder);
            var receipt=await db.OrderPayments.AsNoTracking().SingleAsync(r=>r.Id==p.OrderPaymentId);
            var ready=await VnpayRefundStore.AvailableAsync(db);var requests=ready?await db.VnpayRefunds.AsNoTracking().Where(r=>r.VnpayPaymentId==id).OrderByDescending(r=>r.CreatedAtUtc).ToListAsync():[];
            var rids=requests.Select(r=>r.Id).ToArray();var audit=ready?await db.VnpayRefundAudits.AsNoTracking().Where(a=>rids.Contains(a.RefundId)).OrderBy(a=>a.RecordedAtUtc).ToListAsync():[];
            var verified=p.State==VnpayState.Succeeded&&VnpayStore.Matches(receipt,p);
            var balance=ready&&verified?VnpayRefundBalance.Calculate(receipt.Amount,requests):null;
            var can=ready&&options.Value.RefundEnabled&&await access.RouteAsync(User,"VnpayTransactions","Refund");var notice="";
            if(!ready)notice="Schema refund chưa được duyệt/triển khai; số tiền hoàn chưa được xác minh.";
            else if(!can)notice="Refund chưa bật hoặc tài khoản không có quyền refund.";
            else if(!verified){can=false;notice="Chưa xác minh khoản thu thành công; không được hoàn.";}
            else
            {
                try{VnpayRefundService.AssertEligible(p,receipt,o,balance!);if(await db.tblPointHistory.AnyAsync(h=>h.ReferenceId==o.IdOrder))throw new OrderValueException("Có lịch sử điểm; tạm chặn refund.");}
                catch(OrderValueException e){can=false;notice=e.Message;}
            }
            return View(new VnpayAdminDetail(new(p,o.Customer?.FullName??"Khách",OrderBusinessContext.Branch(o)?.BranchName??"",balance,verified),await db.VnpayIpnEvents.AsNoTracking().Where(e=>e.VnpayPaymentId==id).OrderBy(e=>e.ReceivedAtUtc).ToListAsync(),requests,audit,
                options.Value.QueryDrEnabled&&await access.RouteAsync(User,"VnpayTransactions","Query"),can,notice,ready){IsDelivery=o.OrderType==OrderType.Delivery,DeliveryFee=o.DeliveryFeeAmount});
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception e)when(e is InvalidOperationException or System.Data.Common.DbException){return StatusCode(503,"Không đọc được lịch sử đã xác minh; không thực hiện giao dịch.");}
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Query(Guid id,CancellationToken ct)
    {
        if(!Enabled)return NotFound();if(!options.Value.Enabled)return StatusCode(503,"Chưa nhập cấu hình VNPAY Sandbox vào process demo.");if(!ModelState.IsValid)return BadRequest();
        try{var result=await payments.QueryAsAdminAsync(User,id,ct);TempData["VnpayNotice"]=result.Message;return RedirectToAction(nameof(Details),new{id});}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception e)when(e is InvalidOperationException or System.Data.Common.DbException or DbUpdateException){return StatusCode(503,"Chưa xác minh được kết quả; không thanh toán hoặc gửi yêu cầu hoàn lại.");}
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Refund(Guid id,bool full,int? amount,string reason,Guid requestKey,bool confirmed,CancellationToken ct)
    {
        if(!Enabled)return NotFound();if(!ModelState.IsValid||!confirmed)return BadRequest("Cần xác nhận hoàn tiền.");
        try{await refunds.RefundAsync(User,id,full,amount.GetValueOrDefault(),reason,requestKey,ct);TempData["VnpayNotice"]="Đã xử lý yêu cầu theo trạng thái lưu tại máy chủ. Pending/Unknown chưa phải tiền đã hoàn; không gửi lại.";return RedirectToAction(nameof(Details),new{id});}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(OrderValueException e){TempData["VnpayNotice"]=e.Message;return RedirectToAction(nameof(Details),new{id});}
        catch(Exception e)when(e is InvalidOperationException or DbUpdateException or System.Data.Common.DbException){return StatusCode(503,"Kết quả chưa xác định hoặc schema chưa sẵn sàng; kiểm tra lịch sử, không gửi refund lại.");}
    }
}
