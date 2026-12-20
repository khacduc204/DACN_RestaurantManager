using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Areas.Admin.Controllers;
[Area("Admin"),Authorize,PermissionAuthorize(PermissionKeys.BookingManagement)]
public sealed class BookingWorkflowController(KDContext db,AccessControl access,BookingEmailDispatcher dispatcher):Controller
{
    private async Task<tblBooking?> ScopedAsync(int id)
    {
        var branches=BookingBranchAccess.ReadableBranches(db,HttpContext.RequestServices.GetRequiredService<IConfiguration>(),User,PermissionKeys.BookingManagement);
        return await db.tblBooking.AsNoTracking().SingleOrDefaultAsync(b=>b.IdBooking==id&&branches.Any(br=>br.IdBranch==b.IdBranch));
    }
    public async Task<IActionResult> Index(int bookingId)
    {
        if(!ModelState.IsValid)return BadRequest();var booking=await ScopedAsync(bookingId);if(booking==null)return NotFound();
        return View(new BookingWorkflowViewModel{BookingId=bookingId,Confirmation=await db.BookingConfirmations.AsNoTracking().SingleOrDefaultAsync(x=>x.BookingId==bookingId),
            Emails=await db.BookingEmailOutbox.AsNoTracking().Where(x=>x.BookingId==bookingId).OrderBy(x=>x.CreatedAtUtc).ToListAsync(),
            Refunds=await db.BookingRefundRequests.AsNoTracking().Where(x=>x.BookingId==bookingId).OrderBy(x=>x.RequestedAtUtc).ToListAsync(),
            CanRequestCancellation=BookingCancellationPolicy.CanRequest(booking,false,BookingSchedule.VietnamNow)&&await access.RouteAsync(User,"Bookings","Cancel"),
            CanRetry=await access.RouteAsync(User,"BookingWorkflow",nameof(RetryEmail)),CanProcess=await access.RouteAsync(User,"BookingWorkflow",nameof(ProcessRefund))});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> RetryEmail(Guid id,bool acknowledgeUnknown=false)
    {
        if(!ModelState.IsValid)return BadRequest();var mail=await db.BookingEmailOutbox.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==id);
        if(mail==null||await ScopedAsync(mail.BookingId)==null)return NotFound();
        try{await dispatcher.RetryAsync(id,acknowledgeUnknown);return RedirectToAction(nameof(Index),new{bookingId=mail.BookingId});}
        catch(InvalidOperationException ex){return Conflict(ex.Message);}
    }
    private async Task<IActionResult> ProcessBookingSourceAsync(int bookingId,int index,string? version,bool success,string note)
    {
        var actor=await access.CurrentAsync(User);
        if(actor==null || !await VnpayRefundService.HasBookingStoreAsync(db))return Forbid();
        await using var tx=await PaymentTransaction.BeginAsync(db);
        await PaymentTransaction.LockBookingAsync(db,bookingId);
        await PaymentTransaction.LockBookingOrdersAsync(db,bookingId);
        if(await ScopedAsync(bookingId) is not {CheckoutCompleted:true,IdStatus:3,isActive:false,ServiceStartedAtUtc:null,ServiceEndedAtUtc:null})
            return NotFound();
        var journal=await db.Set<BookingRefundObligation>().SingleOrDefaultAsync(x=>x.BookingId==bookingId);
        if(journal==null || Convert.ToBase64String(journal.Version)!=version || index<0 || index>=journal.Sources.Length ||
            journal.History.Any(h=>h.Source==index && h.Success))return Conflict("Yêu cầu đã thay đổi, hãy tải lại.");
        var source=journal.Sources[index];
        if(source.Due<=0 || source.Due>source.Captured-source.AlreadyRefunded-source.Held ||
            !await db.tblOrder.AnyAsync(o=>o.IdOrder==source.OrderId && o.IdBooking==bookingId && o.OrderType==OrderType.DineIn))return Conflict();
        if(source.Method==LedgerMethod.Vnpay && (!HttpContext.RequestServices.GetRequiredService<VnpayPaymentService>().SandboxDemoEnabled ||
            !await access.RouteAsync(User,"VnpayTransactions","Refund")))return Forbid();
        var ids=db.tblOrder.Where(o=>o.IdBooking==bookingId).Select(o=>o.IdOrder);
        if(await db.OrderPayments.AnyAsync(p=>ids.Contains(p.IdOrder) && (p.IsDisputed || p.RefundedAtUtc!=null ||
            p.Status==LedgerStatus.NeedsReview || p.Status==LedgerStatus.Pending || p.Status==LedgerStatus.ReceivedUnallocated)) ||
            await db.VnpayPayments.AnyAsync(v=>ids.Contains(v.IdOrder) && (v.ReviewReason!=null || v.State==VnpayState.NeedsReview ||
                v.State==VnpayState.Pending || v.State==VnpayState.Created)) ||
            await db.VnpayRefunds.AnyAsync(r=>ids.Contains(r.IdOrder) && (r.State==VnpayRefundState.Pending || r.State==VnpayRefundState.Unknown)))
            return Conflict("Có giao dịch cần đối soát.");
        if(source.Receipt is Guid receipt)
        {
            var row=await db.OrderPayments.AsNoTracking().SingleOrDefaultAsync(p=>p.Id==receipt && p.IdOrder==source.OrderId);
            if(row==null || row.Status!=LedgerStatus.Confirmed || row.Amount!=source.Captured || row.ClosedAtUtc!=null ||
                row.ReconciledAtUtc!=null || (await db.OrderPaymentAdjustments.Where(a=>a.IdOrderPayment==receipt)
                    .OrderByDescending(a=>a.Revision).Select(a=>(LedgerMethod?)a.AfterMethod).FirstOrDefaultAsync()??row.PaymentMethod)!=source.Method)
                return Conflict("Chứng từ đã thay đổi.");
            if(source.Method==LedgerMethod.Vnpay && !(await VnpayStore.EvidenceAsync(db,[row]))
                .Any(v=>v.Environment=="Sandbox" && VnpayStore.Matches(row,v)))return Conflict();
            var balance=VnpayRefundBalance.Calculate(row.Amount,await db.VnpayRefunds.Where(r=>r.OrderPaymentId==receipt).ToListAsync());
            if(balance.Refunded!=source.AlreadyRefunded || balance.Available<source.Due)return Conflict();
        }
        else if(source.Method!=LedgerMethod.Cash || !await db.tblOrder.AnyAsync(o=>o.IdOrder==source.OrderId &&
            o.PaymentTime!=null && o.TotalCost==source.Captured && o.PaymentMethod==BookingFinancialEvidence.Cash))return Conflict();
        journal.HistoryJson=System.Text.Json.JsonSerializer.Serialize(journal.History.Append(
            new BookingRefundEvent(index,success,actor.IdUser,DateTime.UtcNow,note)));
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return RedirectToAction("Details","Bookings",new {id=bookingId});
    }

    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> ProcessRefund(Guid id,byte status,string? note,int? bookingId=null,int source=-1,string? version=null)
    {
        if(!ModelState.IsValid||status is not(1 or 2)||string.IsNullOrWhiteSpace(note)||note.Length>500)return BadRequest();
        if(bookingId.HasValue && id==Guid.Empty)
            return await ProcessBookingSourceAsync(bookingId.Value,source,version,status==1,note.Trim());
        var request=await db.BookingRefundRequests.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==id);
        if(request==null||await ScopedAsync(request.BookingId)==null)return NotFound();
        var actor=await access.CurrentAsync(User);if(actor==null)return Forbid();
        await using var tx=await PaymentTransaction.BeginAsync(db);await PaymentTransaction.LockBookingAsync(db,request.BookingId);
        var row=await db.BookingRefundRequests.SingleAsync(x=>x.Id==id);await db.Entry(row).ReloadAsync();
        if(row.Status!=RefundDemoState.PendingDemo)return Conflict("Yêu cầu đã được xử lý; không sửa lại lịch sử.");
        row.Status=(RefundDemoState)status;row.ProcessedAtUtc=DateTime.UtcNow;row.ProcessedByUserId=actor.IdUser;row.Note=note.Trim();
        await db.SaveChangesAsync();await tx.CommitAsync();return RedirectToAction(nameof(Index),new{bookingId=row.BookingId});
    }
}
