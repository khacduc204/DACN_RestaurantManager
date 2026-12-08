using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

// Legacy Booking-only routes may resolve exactly one order; never select first/latest.
// This is identity validation, not authorization or a replacement for locked business guards.
public static class BookingOrderIdentity
{
    public static Task<int?> ResolveAsync(KDContext db, int? bookingId, int? orderId) =>
        ResolveAsync(db.tblOrder, bookingId, orderId);

    internal static async Task<int?> ResolveAsync(IQueryable<tblOrder> orders, int? bookingId, int? orderId)
    {
        if (bookingId is <= 0 || orderId is <= 0 || (!bookingId.HasValue && !orderId.HasValue))
            throw new BookingOrderIdentityException("Định danh Booking/Order không hợp lệ.", false);
        if (orderId.HasValue)
        {
            var order = await orders.AsNoTracking().Where(o => o.IdOrder == orderId.Value)
                .Select(o => new { o.IdOrder, o.IdBooking }).SingleOrDefaultAsync();
            if (order == null || !order.IdBooking.HasValue || (bookingId.HasValue && order.IdBooking != bookingId))
                throw new BookingOrderIdentityException("Không tìm thấy Order thuộc Booking được chỉ định.", false);
            return order.IdOrder;
        }
        var ids = await orders.AsNoTracking().Where(o => o.IdBooking == bookingId)
            .Select(o => o.IdOrder).Take(2).ToListAsync();
        if (ids.Count > 1)
            throw new BookingOrderIdentityException("Booking có nhiều Order; không thể tự chọn hóa đơn. Cần kiểm tra dữ liệu.", true);
        return ids.Count == 1 ? ids[0] : null;
    }
}

public sealed class BookingOrderIdentityException(string message, bool ambiguous) : InvalidOperationException(message)
{
    public bool Ambiguous { get; } = ambiguous;
}
