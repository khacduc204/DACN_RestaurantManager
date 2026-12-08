using KD_Restaurant.Models;
namespace KD_Restaurant.ViewModels;
public sealed class BookingWorkflowViewModel
{
    public bool CanRequestCancellation { get; set; }
    public int BookingId { get; set; }
    public tblBookingConfirmation? Confirmation { get; set; }
    public List<tblBookingEmailOutbox> Emails { get; set; } = new();
    public List<tblBookingRefundRequest> Refunds { get; set; } = new();
    public bool CanRetry { get; set; }
    public bool CanProcess { get; set; }
}
