using KD_Restaurant.Models;

namespace KD_Restaurant.Services;

public enum BookingLifecycle { Unknown, Reserved, Serving, Cancelled, Finished }
public enum OrderFinancialState { Unknown, Open, Paid, Voided }
public enum OrderReadiness { Unknown, Open, Paid, Voided, Pending, PaymentReceived, NeedsReview }

// Supplied by the Booking service. Legacy Order.TimeIn/TimeOut are not a source for this clock.
public sealed record BookingServiceState(BookingLifecycle Lifecycle,
    DateTimeOffset? ServiceStartedAtUtc, DateTimeOffset? ServiceEndedAtUtc);

// The caller must verify the financial facts (including BO-03 consistency and Void evidence).
// null Payments denotes unavailable/incomplete evidence; an empty list denotes a verified absence.
public sealed record OrderFinancialEvidence(OrderFinancialState State, bool HasPaymentTime,
    bool HasItems, bool FinancialDataVerified, IReadOnlyList<MomoPaymentState>? Payments,
    bool IsAuditedInternalTestCancellation = false, bool IsAuditedCustomerCancellation = false,
    OrderReadiness? LedgerReadiness = null);

public static class BookingOrderGuards
{
    public static BookingLifecycle GetBookingLifecycle(tblBooking? booking) => booking switch
    {
        { isActive: true, IdStatus: 1 } => BookingLifecycle.Reserved,
        { isActive: true, IdStatus: 2 } => BookingLifecycle.Serving,
        { isActive: false, IdStatus: 3 } => BookingLifecycle.Cancelled,
        { isActive: false, IdStatus: 4 } => BookingLifecycle.Finished,
        _ => BookingLifecycle.Unknown
    };

    public static bool CanEditBooking(BookingLifecycle booking) => booking is BookingLifecycle.Reserved or BookingLifecycle.Serving;

    public static OrderReadiness GetOrderReadiness(OrderFinancialEvidence order)
    {
        if (!order.FinancialDataVerified) return OrderReadiness.Unknown;
        if(order.LedgerReadiness.HasValue)return order.LedgerReadiness.Value;
        // Set only by the exact 3043/3053 audit check; original payment evidence is retained.
        if ((order.IsAuditedInternalTestCancellation || order.IsAuditedCustomerCancellation) && order.State == OrderFinancialState.Voided && !order.HasPaymentTime)
            return OrderReadiness.Voided;
        var payment = ClassifyPayment(order.Payments);
        return (order.State, order.HasPaymentTime, payment) switch
        {
            (OrderFinancialState.Open, false, PaymentEvidence.None) => OrderReadiness.Open,
            (OrderFinancialState.Open, false, PaymentEvidence.Pending) => OrderReadiness.Pending,
            (OrderFinancialState.Open, false, PaymentEvidence.Received) => OrderReadiness.PaymentReceived,
            (OrderFinancialState.Open, false, PaymentEvidence.Review) => OrderReadiness.NeedsReview,
            (OrderFinancialState.Paid, true, PaymentEvidence.None or PaymentEvidence.Succeeded) => OrderReadiness.Paid,
            (OrderFinancialState.Voided, false, PaymentEvidence.None) => OrderReadiness.Voided,
            _ => OrderReadiness.Unknown
        };
    }

    public static bool CanEditOrder(BookingLifecycle booking, OrderFinancialEvidence order) =>
        CanEditBooking(booking) && GetOrderReadiness(order) == OrderReadiness.Open;

    // Starting payment is separate from applying an authenticated, previously captured receipt.
    public static bool CanStartPayment(BookingLifecycle booking, OrderFinancialEvidence order) =>
        order.HasItems && CanEditOrder(booking, order);

    public static bool HasOutstandingObligations(IReadOnlyCollection<OrderFinancialEvidence>? orders,
        bool bookingPaymentObligationsResolved) =>
        !bookingPaymentObligationsResolved || orders == null ||
        orders.Any(order => GetOrderReadiness(order) is not (OrderReadiness.Paid or OrderReadiness.Voided));

    // Advisory only. In a writer both checks must run under a shared Booking gate
    // with complete Order/payment evidence, in the transaction used for the write.
    public static bool CanCreateAdditionalOrder(BookingServiceState booking,
        IReadOnlyCollection<OrderFinancialEvidence>? orders, bool bookingPaymentObligationsResolved) =>
        IsServing(booking) && !HasOutstandingObligations(orders, bookingPaymentObligationsResolved);

    public static bool CanFinishBooking(BookingServiceState booking,
        IReadOnlyCollection<OrderFinancialEvidence>? orders, bool bookingPaymentObligationsResolved) =>
        IsServing(booking) && !HasOutstandingObligations(orders, bookingPaymentObligationsResolved);

    private static bool IsServing(BookingServiceState booking) =>
        booking.Lifecycle == BookingLifecycle.Serving && booking.ServiceEndedAtUtc == null;

    private static PaymentEvidence ClassifyPayment(IReadOnlyList<MomoPaymentState>? states)
    {
        if (states == null) return PaymentEvidence.Unknown;
        var result = PaymentEvidence.None;
        foreach (var state in states)
        {
            if (state == MomoPaymentState.Failed) continue;
            if (result != PaymentEvidence.None) return PaymentEvidence.Unknown;
            result = state switch
            {
                MomoPaymentState.Pending => PaymentEvidence.Pending,
                MomoPaymentState.PaymentReceived => PaymentEvidence.Received,
                MomoPaymentState.NeedsReview => PaymentEvidence.Review,
                MomoPaymentState.Succeeded => PaymentEvidence.Succeeded,
                _ => PaymentEvidence.Unknown
            };
        }
        return result;
    }

    private enum PaymentEvidence { None, Unknown, Pending, Received, Review, Succeeded }
}
