using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Services;

public static class BookingCancellationPolicy
{
    public const string RestaurantPrefix = "[Nhà hàng hủy] ";
    public const string CustomerPrefix = "[Khách yêu cầu] ";
    public const string NoShowPrefix = "[Khách không đến / boom đơn] ";
    public static bool CanRequest(tblBooking booking, bool noShow, DateTime vietnamNow, IConfiguration? configuration = null)
    {
        if (!booking.CheckoutCompleted || BookingOrderGuards.GetBookingLifecycle(booking) != BookingLifecycle.Reserved || booking.ServiceStartedAtUtc.HasValue ||
            booking.ServiceEndedAtUtc.HasValue || booking.FinishedByUserId.HasValue || booking.PrePayment.GetValueOrDefault() != 0) return false;
        var grace = BookingSchedule.LateArrivalMinutes;
        if (noShow)
        {
            var enabled = configuration?["BookingCancellation:NoShowEnabled"];
            if (enabled != null && (!bool.TryParse(enabled, out var allow) || !allow)) return false;
        }
        var late = BookingSchedule.Appointment(booking.BookingDate, booking.TimeSlot) is DateTime appointment && vietnamNow >= appointment.AddMinutes(grace);
        // Staff may act on an explicit customer request after assignment, before service starts.
        // Customer self-cancel uses a separate policy and remains locked by confirmation.
        return !noShow || late;
    }
    // A terminal, verified unpaid ledger is history, not an outstanding collection.
    // GET and POST share this check; writers must hold Booking/Order locks.
    public static async Task<bool> FinanciallyAllowedAsync(KDContext db, int bookingId) =>
        await FinanciallyAllowedAsync(db, await db.tblOrder.AsNoTracking().Where(o=>o.IdBooking==bookingId).ToListAsync());
    public static async Task<bool> FinanciallyAllowedAsync(KDContext db, IReadOnlyCollection<tblOrder> orders)
    {
        if (orders.Count == 0 || !await PaymentLedgerStore.AvailableAsync(db)) return true;
        var ids = orders.Select(o => o.IdOrder).ToArray();
        if (!await db.OrderPayments.AnyAsync(p => ids.Contains(p.IdOrder))) return true;
        return await BookingLedgerCancellation.AllowedAsync(db, orders);
    }
    internal static bool HasUnservedAuditShape(tblBooking booking, tblOrder order) =>
        BookingOrderGuards.GetBookingLifecycle(booking) == BookingLifecycle.Cancelled && !booking.ServiceStartedAtUtc.HasValue &&
        !booking.ServiceEndedAtUtc.HasValue && OrderVoidPolicy.HasCompleteAudit(order) &&
        (order.VoidReason!.StartsWith(RestaurantPrefix, StringComparison.Ordinal) || order.VoidReason.StartsWith(CustomerPrefix, StringComparison.Ordinal) || order.VoidReason.StartsWith(NoShowPrefix, StringComparison.Ordinal)) &&
        order.PaymentTime == null && order.TotalCost == null && order.TimeIn == null && order.TimeOut == null &&
        order.PointsEarned.GetValueOrDefault() == 0 && order.Status is null or 1;
}
