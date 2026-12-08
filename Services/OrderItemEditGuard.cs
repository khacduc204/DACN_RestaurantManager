using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KD_Restaurant.Services;

// This lease keeps the state check and detail writes under the same database locks.
public sealed class OrderItemEditGuard : IAsyncDisposable
{
    private readonly IDbContextTransaction transaction;
    public tblBooking Booking { get; }
    public tblOrder? Order { get; }
    public bool RequiresExplicitOrderId { get; }
    private OrderItemEditGuard(IDbContextTransaction transaction, tblBooking booking, tblOrder? order, bool multiOrder = false)
        => (this.transaction, Booking, Order, RequiresExplicitOrderId) = (transaction, booking, order, multiOrder);

    public static async Task<OrderItemEditGuard> OpenAsync(KDContext db, MomoSettlementService settlement,
        int bookingId, int? expectedOrderId = null)
    {
        // Discovery only, before Serializable: never hold a detail/shared Order lock while waiting for Order U.
        var ids = await db.tblOrder.AsNoTracking().Where(o => o.IdBooking == bookingId)
            .Select(o => o.IdOrder).Take(2).ToListAsync();
        if (ids.Count > 1 && expectedOrderId.HasValue)
            return await OpenMultipleAsync(db, settlement, bookingId, expectedOrderId.Value);
        if (ids.Count > 1 || (expectedOrderId.HasValue && (ids.Count != 1 || ids[0] != expectedOrderId)))
            throw new OrderItemEditException("Không xác định được một đơn hàng duy nhất để chỉnh món.");
        var tx = await PaymentTransaction.BeginAsync(db);
        try
        {
            if (ids.Count == 1) await PaymentTransaction.LockOrderAsync(db, ids[0]);
            else
            {
                // Match CheckIn's creation lock, but never wait for Order while holding Booking U.
                await PaymentTransaction.LockBookingAsync(db, bookingId);
                if (await db.tblOrder.AnyAsync(o => o.IdBooking == bookingId))
                    throw new OrderItemEditException("Đơn vừa được tạo ở thao tác khác. Vui lòng tải lại trang.");
            }
            // CheckIn locks Booking before Order. If it already holds Booking X, fail rather than
            // wait for Booking while we hold Order U (the opposite lock order).
            var bookingQuery = db.Database.IsSqlServer()
                ? db.tblBooking.FromSqlInterpolated($"SELECT * FROM [tblBooking] WITH (HOLDLOCK, NOWAIT) WHERE [IdBooking] = {bookingId}")
                : db.tblBooking.Where(b => b.IdBooking == bookingId);
            var booking = await bookingQuery.AsNoTracking().SingleOrDefaultAsync();
            var orders = await db.tblOrder.AsNoTracking().Where(o => o.IdBooking == bookingId)
                .Include(o => o.tblOrder_detail).Take(2).ToListAsync();
            if (orders.Count != ids.Count || (ids.Count == 1 && orders[0].IdOrder != ids[0]))
                throw new OrderItemEditException("Dữ liệu đơn vừa thay đổi. Vui lòng tải lại trang.");
            var order = orders.SingleOrDefault();
            var reason = await BlockReasonAsync(db, settlement, booking, order, orders.Count);
            if (reason != null) throw new OrderItemEditException(reason);
            return new OrderItemEditGuard(tx, booking!, order);
        }
        catch { await tx.DisposeAsync(); throw; }
    }

    private static async Task<OrderItemEditGuard> OpenMultipleAsync(KDContext db, MomoSettlementService settlement,
        int bookingId, int expectedOrderId)
    {
        var tx = await PaymentTransaction.BeginAsync(db);
        try
        {
            await PaymentTransaction.LockBookingAsync(db, bookingId);
            await PaymentTransaction.LockBookingOrdersAsync(db, bookingId);
            var booking = await db.tblBooking.AsNoTracking().SingleOrDefaultAsync(b => b.IdBooking == bookingId);
            if (booking == null) throw new OrderItemEditException("Không tìm thấy đặt bàn.");
            var orders = await db.tblOrder.AsNoTracking().Where(o => o.IdBooking == bookingId)
                .Include(o => o.tblOrder_detail).ToListAsync();
            var order = orders.SingleOrDefault(o => o.IdOrder == expectedOrderId);
            var reason = await MultipleOrderBlockReasonAsync(db, settlement, booking, orders, expectedOrderId);
            if (order == null || reason != null)
                throw new OrderItemEditException(reason ?? "Không tìm thấy đơn được chọn.");
            return new OrderItemEditGuard(tx, booking, order, multiOrder: true);
        }
        catch { await tx.DisposeAsync(); throw; }
    }

    private static async Task<string?> MultipleOrderBlockReasonAsync(KDContext db, MomoSettlementService settlement,
        tblBooking booking, IReadOnlyCollection<tblOrder> orders, int orderId)
    {
        var evidence = await BookingFinancialEvidence.ReadAsync(db, settlement, booking, orders);
        var lifecycle = BookingOrderGuards.GetBookingLifecycle(booking);
        if (lifecycle != BookingLifecycle.Serving || booking.ServiceEndedAtUtc.HasValue ||
            !evidence.TryGetValue(orderId, out var target) || !BookingOrderGuards.CanEditOrder(lifecycle, target) ||
            BookingOrderGuards.HasOutstandingObligations(evidence.Where(entry => entry.Key != orderId)
                .Select(entry => entry.Value).ToArray(), booking.PrePayment.GetValueOrDefault() == 0))
            return "Không xác định được một đơn mở có thể chỉnh món. Cần kiểm tra các đơn và giao dịch.";
        return null;
    }

    // Read-only advisory for the view; OpenAsync always checks again under locks on POST.
    public static async Task<string?> BlockReasonAsync(KDContext db, MomoSettlementService settlement,
        tblBooking? booking, tblOrder? order, int orderCount)
    {
        if (booking == null || !booking.CheckoutCompleted || booking.ServiceEndedAtUtc.HasValue ||
            !BookingOrderGuards.CanEditBooking(BookingOrderGuards.GetBookingLifecycle(booking)))
            return "Đặt bàn đã đóng, đã hủy hoặc có trạng thái không hợp lệ; không thể chỉnh món.";
        if (orderCount > 1 && order != null)
        {
            var orders = await db.tblOrder.AsNoTracking().Where(o => o.IdBooking == booking.IdBooking)
                .Include(o => o.tblOrder_detail).ToListAsync();
            return await MultipleOrderBlockReasonAsync(db, settlement, booking, orders, order.IdOrder);
        }
        if (orderCount > 1 || (orderCount == 1 && order == null))
            return "Booking có dữ liệu đơn không xác định; cần kiểm tra trước khi chỉnh món.";
        if (order == null) return null;
        if (order.HasVoidMarker) return "Đơn đã được hủy (Void), không thể chỉnh món.";
        if (order.PaymentTime.HasValue)
            return "Đơn đã thanh toán, không thể chỉnh món. Phần gọi thêm phải lập đơn phát sinh riêng; chức năng này chưa được hỗ trợ tại đây.";
        var evidence = (await BookingFinancialEvidence.ReadAsync(db, settlement, booking, [order]))[order.IdOrder];
        if (BookingOrderGuards.GetOrderReadiness(evidence) != OrderReadiness.Open)
            return "Đơn có giao dịch hoặc dữ liệu tài chính cần đối soát; không thể chỉnh món.";
        return null;
    }
    public Task CommitAsync() => transaction.CommitAsync();
    public ValueTask DisposeAsync() => transaction.DisposeAsync();
}

public sealed class OrderItemEditException(string message) : InvalidOperationException(message);
