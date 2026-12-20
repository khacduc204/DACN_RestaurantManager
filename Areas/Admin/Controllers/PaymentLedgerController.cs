using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using KD_Restaurant.Security;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Areas.Admin.Controllers;

[Area("Admin"),Authorize]
public sealed class PaymentLedgerController(OrderPaymentService payments,IOptions<PaymentLedgerOptions> options,
    KDContext db,AccessControl access,MomoSettlementService settlement,TimeProvider clock,VnpayPaymentService vnpay,
    IOptions<VnpayOptions> vnpayOptions):Controller
{
    public async Task<IActionResult> Index(int orderId)
    {
        if(!options.Value.Enabled)return NotFound();
        if(!ModelState.IsValid||orderId<=0)return BadRequest();
        try
        {
            var summary=await payments.ReadAsync(User,orderId); // Authorizes before any page data is read.
            if(WantsJson)return Ok(summary); // Preserve the foundation API for explicit JSON callers.
            var branches=await access.BranchesAsync(User);
            var order=await db.tblOrder.AsNoTracking().Include(o=>o.Booking).ThenInclude(b=>b.Branch)
                .Include(o=>o.tblOrder_detail).SingleOrDefaultAsync(o=>o.IdOrder==orderId&&branches.Any(b=>b.IdBranch==o.Booking.IdBranch));
            if(order==null)return Forbid();
            var ready=await PaymentLedgerStore.AvailableAsync(db);
            var legacy=summary==null;
            var proof=legacy?(await BookingFinancialEvidence.ReadAsync(db,settlement,order.Booking,[order]))[orderId]:null;
            var readiness=summary?.Readiness??BookingOrderGuards.GetOrderReadiness(proof!);
            var canCollect=ready&&await access.RouteAsync(User,"PaymentLedger","Confirm")&&
                !order.PaymentTime.HasValue&&!MomoSettlementService.IsClosed(order)&&
                order.Booking.Branch?.IsActive==true&&order.Booking.PrePayment.GetValueOrDefault()==0&&
                order.PointsRedeemed.GetValueOrDefault()==0&&order.RedeemAmount.GetValueOrDefault()==0&&
                (legacy?readiness==OrderReadiness.Open:summary!.Verified&&summary.Held==0&&summary.Available>0&&!summary.FullyCollected);
            if(legacy&&canCollect)
                canCollect=order.PayableAmount>0&&!await db.tblMomoPayment.AnyAsync(p=>p.IdOrder==orderId)&&
                    !await db.tblPointHistory.AnyAsync(p=>p.ReferenceId==orderId)&&
                    !(await TenderStore.AvailableAsync(db)&&await db.PaymentTenders.AnyAsync(p=>p.IdOrder==orderId));
            var now=clock.GetUtcNow().UtcDateTime;
            var rows=(summary?.Payments??[]).OrderBy(p=>p.CreatedAtUtc).ThenBy(p=>p.Id).Select(p=>
            {
                var latest=summary!.Adjustments.Where(a=>a.IdOrderPayment==p.Id).MaxBy(a=>a.Revision);
                var decision=summary.AdjustmentOptions[p.Id];
                return new LedgerReceiptRow(p,latest?.AfterMethod??p.PaymentMethod,latest?.Revision??0,decision.Allowed,
                    decision.Message,decision.DeadlineUtc,decision.RemainingLabel);
            }).ToArray();
            var actorIds=rows.Select(r=>r.Payment.ActorId).Concat(summary?.Adjustments.Select(a=>a.ActorId)??[]).Distinct().ToArray();
            var providerRows=rows.Where(r=>r.Payment.PaymentProvider==LedgerProvider.Vnpay).Select(r=>r.Payment.Id).ToArray();
            var attempts=providerRows.Length==0?new Dictionary<Guid,Guid>():await db.VnpayPayments.AsNoTracking()
                .Where(v=>v.IdOrder==orderId&&providerRows.Contains(v.OrderPaymentId)).ToDictionaryAsync(v=>v.OrderPaymentId,v=>v.Id);
            var actors=await db.tblUser.AsNoTracking().Where(u=>actorIds.Contains(u.IdUser))
                .Select(u=>new{u.IdUser,u.FirstName,u.LastName,u.UserName}).ToListAsync();
            var state=readiness switch
            {
                OrderReadiness.Paid=>("Đã thanh toán","success"),OrderReadiness.Open=>("Chưa thanh toán","secondary"),
                OrderReadiness.Pending=>("Chưa thu đủ / đang chờ","warning"),OrderReadiness.PaymentReceived=>("Chờ ghi nhận thanh toán","warning"),
                OrderReadiness.NeedsReview=>("Cần xem xét","danger"),OrderReadiness.Voided=>("Đã hủy","secondary"),_ =>("Chưa xác minh","danger")
            };
            return View(new PaymentLedgerPageViewModel
            {
                OrderId=orderId,BookingId=order.IdBooking,BranchName=order.Booking.Branch?.BranchName,Ready=ready,HasLedger=!legacy,
                ShowAmounts=!legacy||readiness==OrderReadiness.Open,CanCollect=canCollect,NowUtc=now,
                CanPrintInvoice=readiness==OrderReadiness.Paid&&await access.RouteAsync(User,"Bookings","Invoice"),
                CanStartVnpay=canCollect&&vnpayOptions.Value.Enabled&&await access.RouteAsync(User,"PaymentLedger","Vnpay"),VnpayAttempts=attempts,
                Summary=summary??PaymentLedgerSummary.Calculate(order,[]),StateLabel=state.Item1,StateClass=state.Item2,Receipts=rows,
                CollectionNotice=!ready?"Schema Payment Ledger chưa sẵn sàng. Không thể ghi nhận khoản thu.":
                    canCollect?null:"Không thể thu thêm trên trạng thái hiện tại. Các khoản legacy/MoMo không được chuyển hoặc thu lại ở đây.",
                Actors=actors.ToDictionary(u=>u.IdUser,u=>string.IsNullOrWhiteSpace((u.FirstName+" "+u.LastName).Trim())?u.UserName:(u.FirstName+" "+u.LastName).Trim())
            });
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception ex)when(ex is System.Data.Common.DbException or InvalidOperationException)
        {
            const string message="Chưa xác minh được lịch sử Payment Ledger; không dùng dữ liệu thay thế.";
            if(WantsJson)return StatusCode(503,message);
            Response.StatusCode=503;return View(new PaymentLedgerPageViewModel{Error=message});
        }
    }
    [HttpPost,ValidateAntiForgeryToken]
    public Task<IActionResult> Confirm(int orderId,LedgerMethod method,int amount,Guid requestKey,bool receivedVerified,string? evidence,bool ui=false)=>
        Run(orderId,ui,()=>payments.ConfirmAsync(User,orderId,method,amount,requestKey,receivedVerified,evidence));
    [HttpPost,ValidateAntiForgeryToken]
    public Task<IActionResult> Adjust(int orderId,Guid paymentId,LedgerMethod method,int revision,Guid requestKey,string reason,string evidence,bool ui=false)=>
        Run(orderId,ui,()=>payments.AdjustAsync(User,orderId,paymentId,method,revision,requestKey,reason,evidence));
    private bool WantsJson=>Request.Headers.Accept.Any(h=>h?.Contains("application/json",StringComparison.OrdinalIgnoreCase)==true);
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Vnpay(int orderId,Guid requestKey,int amount)
    {
        if(!options.Value.Enabled||!vnpayOptions.Value.Enabled)return NotFound();if(!ModelState.IsValid)return BadRequest();
        try{var result=await vnpay.StartCounterAsync(User,orderId,requestKey,HttpContext.Connection.RemoteIpAddress?.ToString()??"127.0.0.1",amount);return RedirectToAction(nameof(VnpayQr),new{id=result.Id});}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(OrderValueException e){TempData["LedgerError"]=e.Message;return RedirectToAction(nameof(Index),new{orderId});}
        catch(Exception e)when(e is InvalidOperationException or DbUpdateException or System.Data.Common.DbException){return StatusCode(503,"Chưa tạo được VNPAY; kiểm tra cấu hình và lịch sử trước khi thử lại.");}
    }
    [HttpGet]
    public async Task<IActionResult> VnpayQr(Guid id)
    {
        if(!options.Value.Enabled||!vnpayOptions.Value.Enabled)return NotFound();
        Response.Headers.CacheControl="no-store";Response.Headers["Referrer-Policy"]="no-referrer";
        try
        {
            var page=await vnpay.ReadCounterAsync(User,id,HttpContext.Connection.RemoteIpAddress?.ToString()??"127.0.0.1");
            if(page.Url!=null){using var generator=new QRCoder.QRCodeGenerator();using var data=generator.CreateQrCode(page.Url,QRCoder.QRCodeGenerator.ECCLevel.M);using var qr=new QRCoder.SvgQRCode(data);ViewData["QrSvg"]=qr.GetGraphic(4);}
            return View(page);
        }
        catch(UnauthorizedAccessException){return NotFound();}
        catch(InvalidOperationException){return StatusCode(503,"Chưa xác minh được yêu cầu VNPAY.");}
    }
    [HttpPost,ValidateAntiForgeryToken,ActionName("VnpayQr")]
    [PermissionAuthorize(PermissionKeys.BookingManagement+".reconcile")]
    public async Task<IActionResult> VnpayQuery(Guid id,CancellationToken ct)
    {
        if(!options.Value.Enabled||!vnpayOptions.Value.Enabled)return NotFound();
        try{var result=await vnpay.QueryCounterAsync(User,id,ct);TempData["VnpayNotice"]=result.Message;return RedirectToAction(nameof(VnpayQr),new{id});}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception e)when(e is InvalidOperationException or DbUpdateException or System.Data.Common.DbException){return StatusCode(503,"Chưa xác minh được trạng thái; không tạo giao dịch khác.");}
    }
    private async Task<IActionResult> Run(int orderId,bool ui,Func<Task<Guid>> action)
    {
        if(!options.Value.Enabled)return NotFound();
        if(!ModelState.IsValid)return BadRequest();
        try
        {
            var id=await action();
            if(ui)
            {
                TempData["LedgerNotice"]="Đã ghi nhận thao tác. Số liệu dưới đây được tải lại từ server.";
                if(!WantsJson)return RedirectToAction(nameof(Index),new{orderId});
            }
            return Ok(new{Id=id});
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(OrderValueException ex)
        {
            if(ui&&!WantsJson){TempData["LedgerError"]=ex.Message;return RedirectToAction(nameof(Index),new{orderId});}
            return Conflict(ex.Message);
        }
        catch(Exception ex)when(ex is System.Data.Common.DbException or Microsoft.EntityFrameworkCore.DbUpdateException or InvalidOperationException)
        {return StatusCode(503,"Chưa xác nhận kết quả. Hãy tải lại lịch sử trước khi thu hoặc gửi lại.");}
    }
}
