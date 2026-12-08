using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

internal static class BookingOrderCreation
{
    // The new Booking and its first Order are committed in the caller's transaction.
    internal static tblOrder StageForNewBooking(KDContext db, tblBooking booking, DateTime now, DateTime? legacyTimeIn = null)
    {
        RequireTransaction(db);
        if (db.Entry(booking).State != EntityState.Added || booking.tblOrder.Count != 0 ||
            !BookingOrderGuards.CanEditBooking(BookingOrderGuards.GetBookingLifecycle(booking)) ||
            booking.IdBranch is null or <= 0)
            throw new InvalidOperationException("A new active Booking with a branch is required for its first Order.");

        var order = Stage(db, booking, now, legacyTimeIn);
        order.Booking = booking;
        order.Customer = booking.Customer;
        return order;
    }

    // The caller authorizes the persisted Booking and holds its lock before loading it.
    internal static async Task<tblOrder> StageFirstAsync(KDContext db, tblBooking booking, DateTime now, DateTime? legacyTimeIn = null)
    {
        RequireTransaction(db);
        await PaymentTransaction.LockBookingAsync(db, booking.IdBooking);
        if (!BookingOrderGuards.CanEditBooking(BookingOrderGuards.GetBookingLifecycle(booking)) ||
            booking.ServiceEndedAtUtc.HasValue || booking.IdBranch is null or <= 0 ||
            await db.tblOrder.AnyAsync(o => o.IdBooking == booking.IdBooking))
            throw new OrderItemEditException("Không thể tạo đơn đầu tiên. Cần kiểm tra trạng thái đặt bàn và đơn hiện có.");

        return Stage(db, booking, now, legacyTimeIn);
    }

    // The caller holds the Booking lock and authorizes the branch before this method reads Orders.
    internal static async Task<tblOrder> StageAdditionalAsync(KDContext db, MomoSettlementService settlement,
        tblBooking booking, tblMenuItem item, int quantity, DateTime now)
    {
        RequireTransaction(db);
        await PaymentTransaction.LockBookingOrdersAsync(db, booking.IdBooking);
        if (!await CanCreateAdditionalAsync(db, settlement, booking))
            throw new OrderItemEditException("Không thể mở đơn bổ sung. Đặt bàn phải đang phục vụ và mọi đơn, giao dịch trước phải được xử lý.");

        var price = OrderMoney.CatalogPrice(item.Price, item.PriceSale);
        var original = OrderMoney.NonNegative(item.Price);
        var saleTotal = OrderMoney.Line(quantity, price);
        var originalTotal = OrderMoney.Line(quantity, original);
        var order = Stage(db, booking, now);
        order.IsPristineDraft = false;
        order.TotalAmount = saleTotal;
        order.OriginalAmount = originalTotal;
        var line=ComboCatalog.Line(item,quantity);line.Order=order;db.tblOrder_detail.Add(line);
        return order;
    }

    internal static async Task<bool> CanCreateAdditionalAsync(KDContext db, MomoSettlementService settlement, tblBooking booking)
    {
        if (BookingOrderGuards.GetBookingLifecycle(booking) != BookingLifecycle.Serving || booking.ServiceEndedAtUtc.HasValue)
            return false;
        if (booking.IdTable is int tableId && !await db.tblTables.AnyAsync(t => t.IdTable == tableId &&
            t.isActive && t.Area != null && t.Area.IdBranch == booking.IdBranch))
            return false;
        var orders = await db.tblOrder.AsNoTracking().Where(o => o.IdBooking == booking.IdBooking)
            .Include(o => o.tblOrder_detail).ToListAsync();
        var evidence = await BookingFinancialEvidence.ReadAsync(db, settlement, booking, orders);
        var state = new BookingServiceState(BookingLifecycle.Serving, AsUtc(booking.ServiceStartedAtUtc), null);
        return BookingOrderGuards.CanCreateAdditionalOrder(state, evidence.Values, booking.PrePayment.GetValueOrDefault() == 0);
    }

    private static DateTimeOffset? AsUtc(DateTime? value) =>
        value is DateTime stamp ? new DateTimeOffset(DateTime.SpecifyKind(stamp, DateTimeKind.Utc)) : null;

    private static tblOrder Stage(KDContext db, tblBooking booking, DateTime now, DateTime? legacyTimeIn = null)
    {
        var order = new tblOrder
        {
            IdBooking = booking.IdBooking > 0 ? booking.IdBooking : null,
            IdCustomer = booking.IdCustomer, IdTable = booking.IdTable, OrderDate = now, TimeIn = legacyTimeIn,
            Status = 1, TotalAmount = 0, OriginalAmount = 0, RedeemAmount = 0, PointsRedeemed = 0, PointsEarned = 0,
            IsPristineDraft = true
        };
        db.tblOrder.Add(order);
        return order;
    }

    private static void RequireTransaction(KDContext db)
    {
        if (db.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Order creation requires a write transaction.");
    }
}
