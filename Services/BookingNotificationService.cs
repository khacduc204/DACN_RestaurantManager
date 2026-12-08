using KD_Restaurant.Models;
namespace KD_Restaurant.Services;

// Compatibility facade: callers must enqueue inside their business transaction.
// No SMTP is sent here; the committed outbox is the sole delivery source.
public sealed class BookingNotificationService(KDContext db):IBookingNotificationService
{
    public async Task SendTableAssignmentEmailAsync(tblBooking booking,tblTable table,CancellationToken ct=default)
    {
        if(!await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(db.BookingConfirmations,c=>c.BookingId==booking.IdBooking,ct))
            throw new InvalidOperationException("Confirmation journal must be committed atomically with assignment before notification.");
        await new BookingWorkflowJournal(db).EnqueueAsync(booking,BookingEmailEvent.AssignedConfirmation,table.TableName,false);
    }
    public async Task SendBookingCancelledEmailAsync(tblBooking booking,string? reason,CancellationToken ct=default)
    {
        var refund=await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(db.BookingRefundRequests,r=>r.BookingId==booking.IdBooking,ct);
        await new BookingWorkflowJournal(db).EnqueueAsync(booking,BookingEmailEvent.Cancellation,null,refund);
    }
}
