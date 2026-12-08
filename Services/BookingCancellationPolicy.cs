using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
namespace KD_Restaurant.Services;

public static class BookingCancellationPolicy
{
    public const string CustomerPrefix = "[Khách yêu cầu] ";
    public const string NoShowPrefix = "[Khách không đến / boom đơn] ";
    public static bool CanRequest(tblBooking booking, bool noShow, DateTime vietnamNow, IConfiguration? configuration = null)
    {
        if (!booking.CheckoutCompleted || BookingOrderGuards.GetBookingLifecycle(booking) != BookingLifecycle.Reserved || booking.ServiceStartedAtUtc.HasValue ||
            booking.ServiceEndedAtUtc.HasValue || booking.PrePayment.GetValueOrDefault() != 0) return false;
        var grace = BookingSchedule.LateArrivalMinutes;
        if (noShow)
        {
            var enabled = configuration?["BookingCancellation:NoShowEnabled"];
            if (enabled != null && (!bool.TryParse(enabled, out var allow) || !allow)) return false;
        }
        var late = BookingSchedule.Appointment(booking.BookingDate, booking.TimeSlot) is DateTime appointment && vietnamNow > appointment.AddMinutes(grace);
        // Staff may act on an explicit customer request after assignment, before service starts.
        // Customer self-cancel uses a separate policy and remains locked by confirmation.
        return !noShow || late;
    }
    internal static bool HasUnservedAuditShape(tblBooking booking, tblOrder order) =>
        BookingOrderGuards.GetBookingLifecycle(booking) == BookingLifecycle.Cancelled && !booking.ServiceStartedAtUtc.HasValue &&
        !booking.ServiceEndedAtUtc.HasValue && OrderVoidPolicy.HasCompleteAudit(order) &&
        (order.VoidReason!.StartsWith(CustomerPrefix, StringComparison.Ordinal) || order.VoidReason.StartsWith(NoShowPrefix, StringComparison.Ordinal)) &&
        order.PaymentTime == null && order.TotalCost == null && order.TimeIn == null && order.TimeOut == null &&
        order.PointsEarned.GetValueOrDefault() == 0 && order.Status is null or 1;
}
