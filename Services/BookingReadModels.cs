using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public static class BookingReadModels
{
    // Call only with already authorized Bookings. All children are checked against the
    // persisted Booking customer; no profile/contact supplied by the browser is consulted.
    public static async Task<List<BookingOrderReadViewModel>> OrdersAsync(KDContext db, MomoSettlementService settlement, IReadOnlyCollection<tblBooking> bookings)
    {
        var ids = bookings.Select(b => b.IdBooking).ToArray();
        var owners = bookings.ToDictionary(b => b.IdBooking, b => b.IdCustomer);
        var candidates = await db.tblOrder.AsNoTracking().Include(o => o.tblOrder_detail).ThenInclude(d => d.MenuItem)
            .Where(o => o.IdBooking.HasValue && ids.Contains(o.IdBooking.Value) &&
                db.tblBooking.Any(b => b.IdBooking == o.IdBooking && b.IdCustomer == o.IdCustomer)).ToListAsync();
        var orders = candidates.Where(o => owners[o.IdBooking!.Value] == o.IdCustomer).ToList();
        var evidence = await BookingFinancialEvidence.ReadManyAsync(db, settlement, bookings, orders);
        var orderIds = orders.Select(o => o.IdOrder).ToArray();
        var attempts = await db.tblMomoPayment.AsNoTracking().Where(p => orderIds.Contains(p.IdOrder))
            .Select(p => new BookingPaymentAttemptViewModel { Id = p.Id, OrderId = p.IdOrder, State = p.State, ResultCode = p.ResultCode,
                Amount = p.Amount, CreatedAtUtc = p.CreatedAt }).ToListAsync();
        var cancellations = await db.tblOrder_cancelled.AsNoTracking().Where(c => c.IdOrder.HasValue && orderIds.Contains(c.IdOrder.Value))
            .Select(c => new OrderCancellationHistoryViewModel { Id = c.Id, OrderId = c.IdOrder, ActorId = c.CancelledBy,
                ActorName = c.CancelledByUser == null ? null : ((c.CancelledByUser.LastName ?? "") + " " + (c.CancelledByUser.FirstName ?? "")).Trim(),
                Reason = c.Description, CancelledAt = c.CancelledTime }).ToListAsync();
        return orders.Select(o =>
        {
            var card = new BookingOrderReadViewModel { Id = o.IdOrder, BookingId = o.IdBooking!.Value, CreatedAt = o.OrderDate,
                Goods = o.TotalAmount, Original = o.OriginalAmount, Promotion = o.PromotionDiscountAmount, Code = o.Promotion?.PromotionCodeSnapshot,
                Redeem = o.RedeemAmount.GetValueOrDefault(), Method = o.PaymentMethod, Readiness = BookingOrderGuards.GetOrderReadiness(evidence[o.IdOrder]),
                Items = o.tblOrder_detail.Select(d => new BookingOrderItemViewModel { Id = d.Id, ItemName = d.DisplayName + (d.IdCombo.HasValue ? " (" + d.ComponentSummary + ")" : ""),
                    ImageUrl = d.MenuItem?.Image, Quantity = d.Quantity.GetValueOrDefault(), Price = d.PriceSale, OriginalPrice = d.OriginalPrice, Amount = d.Amount }).ToList(),
                Cancellations = cancellations.Where(c => c.OrderId == o.IdOrder).ToList(), Payments = attempts.Where(p => p.OrderId == o.IdOrder).OrderBy(p => p.Id).ToList() };
            try { OrderMoney.AssertInvariant(o, o.tblOrder_detail, settlement.RedeemUnitVnd); card.Payable = o.PayableAmount; }
            catch (OrderValueException ex) { card.Warning = ex.Message; }
            if (card.Readiness == OrderReadiness.Unknown) card.Warning ??= "Bằng chứng thanh toán chưa nhất quán; cần đối soát.";
            return card;
        }).OrderBy(o => o.Id).ToList();
    }
    public static string State(tblBooking b) => BookingOrderGuards.GetBookingLifecycle(b) switch
    { BookingLifecycle.Reserved => b.IdTable.HasValue ? "Đã phân bàn / chờ khách" : "Chờ xác nhận", BookingLifecycle.Serving => "Đang phục vụ",
        BookingLifecycle.Cancelled => "Đã hủy", BookingLifecycle.Finished => "Đã hoàn thành", _ => "Chưa xác minh trạng thái" };
}
