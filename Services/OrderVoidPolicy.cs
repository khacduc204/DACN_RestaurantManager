using KD_Restaurant.Models;

namespace KD_Restaurant.Services;

internal static class OrderVoidPolicy
{
    internal static bool HasDraftShape(tblOrder order) =>
        order.IsPristineDraft == true && order.Status == 1 && order.tblOrder_detail.Count == 0 && order.Promotion == null &&
        order.PaymentTime == null && order.TimeOut == null && order.TotalCost == null &&
        order.TotalAmount == 0 && order.OriginalAmount == 0 &&
        order.RedeemAmount.GetValueOrDefault() == 0 && order.PointsRedeemed.GetValueOrDefault() == 0 &&
        order.PointsEarned.GetValueOrDefault() == 0 && order.PaymentMethod is null or "" or "Chưa xác định";

    internal static bool CanVoid(tblBooking booking, tblOrder order, OrderFinancialEvidence evidence) =>
        BookingOrderGuards.CanEditBooking(BookingOrderGuards.GetBookingLifecycle(booking)) &&
        !booking.ServiceEndedAtUtc.HasValue && booking.PrePayment.GetValueOrDefault() == 0 &&
        !order.HasVoidMarker && HasDraftShape(order) && evidence.Payments is { Count: 0 } &&
        BookingOrderGuards.GetOrderReadiness(evidence) == OrderReadiness.Open;

    internal static bool HasCompleteAudit(tblOrder order) =>
        order.VoidedAtUtc.HasValue && order.VoidedByUserId is > 0 && !string.IsNullOrWhiteSpace(order.VoidReason);
}
