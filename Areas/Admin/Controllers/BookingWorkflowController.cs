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
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> ProcessRefund(Guid id,byte status,string? note)
    {
        if(!ModelState.IsValid||status is not(1 or 2)||string.IsNullOrWhiteSpace(note)||note.Length>500)return BadRequest();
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
