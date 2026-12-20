using KD_Restaurant.Models;
using KD_Restaurant.Services.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

// Read under the caller's Booking/Order locks in its write transaction.
internal static class BookingFinancialEvidence
{
    internal const string Cash = "Tiền mặt";
    private const string MemberPoints = "Điểm thành viên";

    internal static async Task<Dictionary<int, OrderFinancialEvidence>> ReadAsync(KDContext db,
        MomoSettlementService settlement, tblBooking booking, IReadOnlyCollection<tblOrder> orders)
        => await ReadManyAsync(db, settlement, [booking], orders);

    internal static async Task<Dictionary<int, OrderFinancialEvidence>> ReadManyAsync(KDContext db,
        MomoSettlementService settlement, IReadOnlyCollection<tblBooking> bookings, IReadOnlyCollection<tblOrder> orders)
    {
        if (orders.Count == 0) return new();
        var orderIds = orders.Select(o => o.IdOrder).ToArray();
        ILookup<int, tblMomoPayment>? payments = null;
        if (await settlement.PaymentStoreAvailableAsync())
            payments = (await db.tblMomoPayment.AsNoTracking().Where(p => orderIds.Contains(p.IdOrder))
                .ToListAsync()).ToLookup(p => p.IdOrder);
        var history = (await db.tblPointHistory.AsNoTracking()
            .Where(h => h.ReferenceId.HasValue && orderIds.Contains(h.ReferenceId.Value))
            .Select(h => new PointEntry(h.ReferenceId!.Value, h.ChangeType, h.Points,
                h.MembershipCard == null ? null : h.MembershipCard.IdCustomer))
            .ToListAsync()).ToLookup(h => h.OrderId);
        var tenders = await TenderStore.AvailableAsync(db)
            ? (await db.PaymentTenders.AsNoTracking().Where(p => orderIds.Contains(p.IdOrder)).ToListAsync()).ToLookup(p => p.IdOrder)
            : Array.Empty<tblPaymentTender>().ToLookup(p => p.IdOrder);
        var voidBookings = orders.Where(o => o.HasVoidMarker && !OrderVoidPolicy.HasDraftShape(o)).Select(o => o.IdBooking).ToArray();
        var cancelAudits = voidBookings.Length == 0 ? new List<BookingCancellation>() :
            await db.BookingCancellations.AsNoTracking().Where(a => voidBookings.Contains(a.BookingId)).ToListAsync();
        var bookingMap = bookings.ToDictionary(b => b.IdBooking);
        var ledger=await PaymentLedgerStore.AvailableAsync(db)
            ?(await db.OrderPayments.AsNoTracking().Where(p=>orderIds.Contains(p.IdOrder)).ToListAsync()).ToLookup(p=>p.IdOrder)
            :Array.Empty<OrderPayment>().ToLookup(p=>p.IdOrder);
        var providerEvidence=await VnpayStore.EvidenceAsync(db,ledger.SelectMany(g=>g).ToArray());
        return orders.ToDictionary(o => o.IdOrder, o => Classify(bookingMap.GetValueOrDefault(o.IdBooking ?? -1) ?? new tblBooking { IdBooking = -1 }, o, payments?[o.IdOrder], history[o.IdOrder],
            settlement.RedeemUnitVnd, tenders[o.IdOrder].ToArray(), cancelAudits.Any(a => a.BookingId == o.IdBooking &&
                a.CancelledByUserId == o.VoidedByUserId && a.CancelledAtUtc == o.VoidedAtUtc && a.Reason == o.VoidReason),ledger[o.IdOrder].ToArray(),providerEvidence,settlement.DevelopmentDemoExceptionsEnabled));
    }

    private static OrderFinancialEvidence Classify(tblBooking booking, tblOrder order, IEnumerable<tblMomoPayment>? payments,
        IEnumerable<PointEntry> history, int redeemUnit, tblPaymentTender[] tenders, bool hasCancellationAudit,OrderPayment[] ledger,IReadOnlyList<VnpayPayment> providerEvidence,bool developmentDemoExceptions)
    {
        var hasItems = order.tblOrder_detail.Count > 0;
        var receipts = payments?.ToArray();
        var states = receipts?.Select(p => p.State).ToArray();
        var unverified = new OrderFinancialEvidence(OrderFinancialState.Unknown, order.PaymentTime.HasValue,
            hasItems, false, states);
        if (receipts == null || order.IdBooking != booking.IdBooking || order.IdCustomer != booking.IdCustomer ||
            order.Status is not (null or 1) ||
            receipts.Any(p => p.State is MomoPaymentState.Failed or MomoPaymentState.Pending && p.TransId.HasValue))
            return unverified;

        try { OrderMoney.AssertInvariant(order, order.tblOrder_detail, redeemUnit); }
        catch (OrderValueException) { return unverified; }

        var pointEntries = history.ToArray();
        if (pointEntries.Any(p=>p.Kind is "Restore" or "Reverse"))
        {
            if (booking.IdStatus!=3 || booking.isActive || booking.ServiceStartedAtUtc.HasValue || !order.PaymentTime.HasValue ||
                pointEntries.Any(p=>p.CustomerId!=order.IdCustomer) ||
                !ExactlyMatchesPoints(pointEntries,"Reverse",order.PointsEarned??0) ||
                (pointEntries.Any(p=>p.Kind=="Restore") && !ExactlyMatchesPoints(pointEntries,"Restore",order.PointsRedeemed??0)))
                return unverified;
            // Compare the original receipt with its original loyalty entries only.
            pointEntries=pointEntries.Where(p=>p.Kind is not ("Restore" or "Reverse")).ToArray();
        }
        if (pointEntries.Length == 0 && ledger.Length == 0 && tenders.Length == 0 &&
            InternalTestOrder3043Cancellation.HasAdditionalMomoAuditShape(developmentDemoExceptions,
                booking, order, hasCancellationAudit, receipts))
            return unverified with { State = OrderFinancialState.Voided, FinancialDataVerified = true,
                IsAuditedInternalTestCancellation = true };
        // Closing these exact demo Orders is not a provider failure or a release of its receipt.
        if (pointEntries.Length == 0 && receipts.Length == 0 && tenders.Length == 0 &&
            InternalTestOrder3043Cancellation.HasAdditionalSandboxAuditShape(developmentDemoExceptions,
                booking, order, hasCancellationAudit, ledger, providerEvidence))
            return unverified with { State = OrderFinancialState.Voided, FinancialDataVerified = true,
                IsAuditedInternalTestCancellation = true, LedgerReadiness = OrderReadiness.Voided };
        if(ledger.Length>0)
        {
            var summary=PaymentLedgerSummary.Calculate(order,ledger,providerEvidence:providerEvidence);
            if(hasCancellationAudit && BookingCancellationPolicy.HasUnservedAuditShape(booking,order) &&
                receipts.Length==0 && tenders.Length==0 && pointEntries.Length==0 &&
                order.PointsEarned.GetValueOrDefault()==0 && BookingLedgerCancellation.TerminalUnpaid(order,ledger,providerEvidence))
                return unverified with { State=OrderFinancialState.Voided, FinancialDataVerified=true, LedgerReadiness=OrderReadiness.Voided };
            if(hasCancellationAudit&&booking is {CheckoutCompleted:true,isActive:false,IdStatus:3,IdTable:null,ServiceStartedAtUtc:null,ServiceEndedAtUtc:null}&&
                booking.PrePayment.GetValueOrDefault()==0&&order.VoidReason==BookingWorkflowJournal.CustomerReason&&OrderVoidPolicy.HasCompleteAudit(order)&&
                order.PaymentTime==null&&order.TotalCost==null&&order.TimeIn==null&&order.TimeOut==null&&pointEntries.Length==0&&
                order.PointsEarned.GetValueOrDefault()==0&&receipts.Length==0&&tenders.Length==0&&hasItems&&
                BookingLedgerCancellation.TerminalUnpaid(order,ledger,providerEvidence))
                return unverified with{State=OrderFinancialState.Voided,FinancialDataVerified=true,IsAuditedCustomerCancellation=true,LedgerReadiness=OrderReadiness.Voided};
            if(!summary.Verified||receipts.Length>0||tenders.Length>0||order.HasVoidMarker||!hasItems)return unverified;
            if(order.PaymentTime.HasValue)
            {
                var settled=summary.FullyCollected&&pointEntries.All(p=>p.CustomerId==order.IdCustomer&&p.Kind is "Use" or "Earn")&&
                    ExactlyMatchesPoints(pointEntries,"Use",order.PointsRedeemed.GetValueOrDefault())&&ExactlyMatchesPoints(pointEntries,"Earn",order.PointsEarned.GetValueOrDefault());
                return settled?unverified with{State=OrderFinancialState.Paid,FinancialDataVerified=true,LedgerReadiness=OrderReadiness.Paid}:unverified;
            }
            if(order.TotalCost.HasValue||pointEntries.Length>0||order.PointsEarned.GetValueOrDefault()!=0)return unverified;
            var readiness=ledger.Any(p=>p.Status is LedgerStatus.NeedsReview or LedgerStatus.ReceivedUnallocated)?OrderReadiness.NeedsReview:
                summary.FullyCollected?OrderReadiness.PaymentReceived:summary.Confirmed>0||summary.Held>0?OrderReadiness.Pending:OrderReadiness.Open;
            return unverified with{FinancialDataVerified=true,State=OrderFinancialState.Open,LedgerReadiness=readiness};
        }
        var occupied = tenders.Where(p => TenderStore.Occupies(p.State)).ToArray();
        if (occupied.Length > 0)
        {
            if (order.HasVoidMarker || receipts.Any(p => p.State != MomoPaymentState.Failed || p.TransId != null) ||
                occupied.Any(p => !TenderStore.Matches(p, order) || p.Reference == "" || p.CreatedByUserId <= 0 ||
                    (p.State == TenderState.Succeeded && (!p.SucceededAtUtc.HasValue || p.SucceededAtUtc < p.CreatedAtUtc)))) return unverified;
            var sum = occupied.Where(p => p.State == TenderState.Succeeded).Sum(p => (long)p.Amount);
            if (sum > order.PayableAmount) return unverified;
            if (!order.PaymentTime.HasValue)
                return order.TotalCost.HasValue || order.TimeOut.HasValue || pointEntries.Length != 0 || order.PointsEarned.GetValueOrDefault() != 0
                    ? unverified : unverified with { State = OrderFinancialState.Open, FinancialDataVerified = true,
                        Payments = [occupied.Any(p => p.State == TenderState.NeedsReview) ? MomoPaymentState.NeedsReview : MomoPaymentState.Pending] };
            var paid = sum == order.PayableAmount && occupied.All(p => p.State == TenderState.Succeeded) && hasItems &&
                order.PaymentMethod?.StartsWith(TenderPaymentService.DemoPrefix, StringComparison.Ordinal) == true &&
                pointEntries.All(p => p.CustomerId == order.IdCustomer && p.Kind is "Use" or "Earn") &&
                ExactlyMatchesPoints(pointEntries, "Use", order.PointsRedeemed.GetValueOrDefault()) &&
                ExactlyMatchesPoints(pointEntries, "Earn", order.PointsEarned.GetValueOrDefault());
            return paid ? unverified with { State = OrderFinancialState.Paid, FinancialDataVerified = true, Payments = [] } : unverified;
        }
        if(hasCancellationAudit && booking is {isActive:false,IdStatus:3,IdTable:null,ServiceStartedAtUtc:null,ServiceEndedAtUtc:null} &&
            booking.PrePayment.GetValueOrDefault()==0 && order.VoidReason==BookingWorkflowJournal.CustomerReason &&
            OrderVoidPolicy.HasCompleteAudit(order) && order.PaymentTime==null && order.TotalCost==null &&
            order.TimeIn==null && order.TimeOut==null && pointEntries.Length==0 && order.PointsEarned.GetValueOrDefault()==0 &&
            receipts.All(p=>(p.State==MomoPaymentState.Failed&&p.TransId==null) || (p.State==MomoPaymentState.Pending&&p.TransId==null) ||
                (p.State is MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview && BookingWorkflowJournal.ReceiptMatches(p,order))))
            return unverified with {State=OrderFinancialState.Voided,FinancialDataVerified=true,IsAuditedCustomerCancellation=true};
        if (InternalTestOrder3043Cancellation.HasAuditShape(booking, order, hasCancellationAudit) &&
            pointEntries.Length == 0 && receipts.Length == 1 && receipts[0].Id == 1 &&
            ((receipts[0].State == MomoPaymentState.Pending && receipts[0].TransId == null) ||
             (receipts[0].State == MomoPaymentState.Failed && receipts[0].TransId == null) ||
             (receipts[0].State is MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview &&
              receipts[0].TransId > 0 && receipts[0].CompletedAt.HasValue && MomoResultCodes.IsSuccess(receipts[0].ResultCode))))
            return unverified with { State = OrderFinancialState.Voided, FinancialDataVerified = true, IsAuditedInternalTestCancellation = true };
        if (order.HasVoidMarker)
            return OrderVoidPolicy.HasCompleteAudit(order) &&
                ((OrderVoidPolicy.HasDraftShape(order) && receipts.Length == 0) || (hasCancellationAudit && BookingCancellationPolicy.HasUnservedAuditShape(booking, order) &&
                    receipts.All(p => p.State == MomoPaymentState.Failed && p.TransId == null))) && pointEntries.Length == 0
                ? unverified with { State = OrderFinancialState.Voided, FinancialDataVerified = true }
                : unverified;
        if (!order.PaymentTime.HasValue)
            return order.TimeOut.HasValue || order.TotalCost.HasValue || order.PaymentMethod is Cash or MemberPoints ||
                pointEntries.Length != 0 || order.PointsEarned.GetValueOrDefault() != 0
                ? unverified : unverified with { State = OrderFinancialState.Open, FinancialDataVerified = true };

        if (!hasItems || pointEntries.Any(h => !order.IdCustomer.HasValue || h.CustomerId != order.IdCustomer ||
            h.Kind is not ("Use" or "Earn")) ||
            !ExactlyMatchesPoints(pointEntries, "Use", order.PointsRedeemed.GetValueOrDefault()) ||
            !ExactlyMatchesPoints(pointEntries, "Earn", order.PointsEarned.GetValueOrDefault()))
            return unverified;

        var successfulReceipts = receipts.Where(p => p.State == MomoPaymentState.Succeeded).ToArray();
        var verified = successfulReceipts.Length == 1
            ? MatchesReceipt(successfulReceipts[0], order)
            : successfulReceipts.Length == 0 && (order.PaymentMethod switch
            {
                Cash => order.TotalCost == order.PayableAmount && order.RedeemAmount.GetValueOrDefault() == 0,
                MemberPoints => order.PayableAmount == 0 && order.PointsRedeemed > 0,
                _ => false
            });
        return verified ? unverified with { State = OrderFinancialState.Paid, FinancialDataVerified = true } : unverified;
    }

    private static bool MatchesReceipt(tblMomoPayment payment, tblOrder order) =>
        payment.TransId > 0 && payment.CompletedAt.HasValue && MomoResultCodes.IsSuccess(payment.ResultCode) &&
        !string.IsNullOrWhiteSpace(payment.PartnerCode) &&
        !string.IsNullOrWhiteSpace(payment.RequestId) && !string.IsNullOrWhiteSpace(payment.MomoOrderId) &&
        !string.IsNullOrWhiteSpace(payment.PaymentMethod) && payment.PaymentMethod == order.PaymentMethod &&
        payment.Amount > 0 && PromotionMoney.MatchesPayment(payment, order) &&
        payment.RedeemPoints == order.PointsRedeemed.GetValueOrDefault() &&
        payment.RedeemAmount == order.RedeemAmount.GetValueOrDefault();

    private static bool ExactlyMatchesPoints(IEnumerable<PointEntry> history, string kind, int amount)
    {
        var entries = history.Where(h => h.Kind == kind).ToArray();
        return amount == 0 ? entries.Length == 0 : entries.Length == 1 && entries[0].Points == amount;
    }

    private sealed record PointEntry(int OrderId, string Kind, int Points, int? CustomerId);
}
