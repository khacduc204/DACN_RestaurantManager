using System.Threading;
using System.Threading.Tasks;
using KD_Restaurant.Models;

namespace KD_Restaurant.Services
{
    public interface IBookingNotificationService
    {
        // Enqueue only, inside the caller's business transaction. These methods do
        // not report SMTP delivery; persisted Outbox.Status is the delivery authority.
        Task SendTableAssignmentEmailAsync(tblBooking booking, tblTable table, CancellationToken cancellationToken = default);
        Task SendBookingCancelledEmailAsync(tblBooking booking, string? reason, CancellationToken cancellationToken = default);
    }
}
