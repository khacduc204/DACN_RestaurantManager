using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

// Read-only projection. Never repairs a header or guesses historical prices from catalog.
public static class OrderMoneyDisplay
{
    public static async Task<OrderMoneySummaryViewModel> BuildAsync(KDContext db, MomoSettlementService settlement, tblOrder order)
    {
        var lines = await db.tblOrder_detail.AsNoTracking().Where(d => d.IdOrder == order.IdOrder).ToListAsync();
        if(await PaymentLedgerStore.IsLedgerAsync(db,order.IdOrder))
        {
            var graph=await db.tblOrder.AsNoTracking().Include(o=>o.Booking).Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdOrder==order.IdOrder);
            var rows=await db.OrderPayments.AsNoTracking().Where(p=>p.IdOrder==order.IdOrder).ToListAsync();
            var summary=PaymentLedgerSummary.Calculate(graph,rows,
                await db.OrderPaymentAdjustments.AsNoTracking().Where(a=>a.IdOrder==order.IdOrder).OrderBy(a=>a.Revision).ToListAsync(),await VnpayStore.EvidenceAsync(db,rows));
            var proof=(await BookingFinancialEvidence.ReadAsync(db,settlement,graph.Booking,[graph]))[graph.IdOrder];
            var ready=BookingOrderGuards.GetOrderReadiness(proof);
            summary=summary with{Readiness=ready,Verified=proof.FinancialDataVerified};
            return new(){Ledger=summary,GoodsAmount=graph.TotalAmount,OriginalAmount=graph.OriginalAmount,PromotionDiscountAmount=graph.PromotionDiscountAmount,
                PromotionCode=graph.Promotion?.PromotionCodeSnapshot,RedeemedAmount=graph.RedeemAmount,PayableAmount=graph.PayableAmount,
                RecordedAmount=proof.FinancialDataVerified?summary.Confirmed:null,
                HasOutstanding=ready is OrderReadiness.Unknown or OrderReadiness.Pending or OrderReadiness.PaymentReceived or OrderReadiness.NeedsReview,
                HasUnresolvedMomo=proof.Payments?.Any(p=>p is MomoPaymentState.Pending or MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview)==true,
                IsPaid=ready==OrderReadiness.Paid,
                ConsistencyError=proof.FinancialDataVerified?null:"Payment Ledger chưa đủ bằng chứng; không dùng header thay thế."};
        }
        var payments = await settlement.PaymentStoreAvailableAsync()
            ? await db.tblMomoPayment.AsNoTracking().Where(p => p.IdOrder == order.IdOrder).ToListAsync() : new List<tblMomoPayment>();
        var result = new OrderMoneySummaryViewModel { GoodsAmount = order.TotalAmount, IsPaid = order.PaymentTime.HasValue,
            PromotionDiscountAmount = order.PromotionDiscountAmount, PromotionCode = order.Promotion?.PromotionCodeSnapshot,
            PromotionQuoteExpiresAtUtc = order.Promotion?.QuoteExpiresAtUtc,
            HasOutstanding = payments.Any(p => p.State != MomoPaymentState.Failed && (p.State != MomoPaymentState.Succeeded || !order.PaymentTime.HasValue)) };
        result.HasUnresolvedMomo = result.HasOutstanding;
        try
        {
            if (lines.All(d => d.OriginalPrice.HasValue))
                result.OriginalAmount = OrderMoney.Sum(lines.Select(d => OrderMoney.Line(d.Quantity.GetValueOrDefault(), d.OriginalPrice!.Value)));
            OrderMoney.AssertInvariant(order, lines, settlement.RedeemUnitVnd);
        }
        catch (OrderValueException ex) { result.ConsistencyError = ex.Message; }
        try
        {
            if (!result.GoodsAmount.HasValue) throw new OrderValueException("Tổng tiền món chưa xác định.");
            OrderMoney.AssertRedemption(order, result.GoodsAmount.Value, settlement.RedeemUnitVnd);
            result.PayableAmount = order.PayableAmount;
            result.RedeemedAmount = result.IsPaid ? order.RedeemAmount.GetValueOrDefault() : 0;
            result.PreviewRedeemAmount = result.IsPaid ? 0 : order.RedeemAmount.GetValueOrDefault();
            result.RecordedAmount = result.IsPaid ? order.PayableAmount : 0;
        }
        catch (OrderValueException ex) { result.ConsistencyError ??= ex.Message; }
        if (result.IsPaid && order.RedeemAmount > 0)
        {
            var customerId = order.IdCustomer ?? order.Booking?.IdCustomer;
            var uses = await db.tblPointHistory.AsNoTracking().Where(h => h.ReferenceId == order.IdOrder && h.ChangeType == "Use" &&
                h.MembershipCard != null && h.MembershipCard.IdCustomer == customerId).Select(h => h.Points).ToListAsync();
            if (uses.Count != 1 || uses[0] != order.PointsRedeemed)
            {
                result.RedeemedAmount = null;
                result.RecordedAmount = null;
                result.ConsistencyError ??= "Thiếu lịch sử dùng điểm khớp đơn; không thể xác nhận giảm điểm từ header.";
            }
        }
        // Unique TransId is enforced in SQL. Group defensively for read projections/test providers.
        var receipts = payments.Where(p => p.TransId > 0 && p.Amount >= 0).GroupBy(p => (p.PartnerCode, p.TransId)).Select(g => g.First()).ToList();
        result.ReceiptAwaitingApplication = receipts.Where(p => p.State is MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview ||
            (p.State == MomoPaymentState.Succeeded && !result.IsPaid)).Sum(p => p.Amount);
        var succeeded = receipts.Where(p => p.State == MomoPaymentState.Succeeded).ToList();
        if (succeeded.Any() && result.IsPaid) result.RecordedAmount = succeeded.Sum(p => p.Amount);
        if (order.PaymentTime.HasValue)
        {
            // A caller may have loaded only the header. Verify a read-only graph instead of
            // assigning line navigation collections on a potentially tracked caller entity.
            var proofOrder = await db.tblOrder.AsNoTracking().Include(o => o.Booking).Include(o => o.tblOrder_detail)
                .SingleOrDefaultAsync(o => o.IdOrder == order.IdOrder);
            var booking = proofOrder?.Booking;
            var verified = booking != null && BookingOrderGuards.GetOrderReadiness(
                (await BookingFinancialEvidence.ReadAsync(db, settlement, booking, [proofOrder!]))[order.IdOrder]) == OrderReadiness.Paid;
            if (!verified)
            {
                result.IsPaid = false;
                result.RecordedAmount = null;
                result.RedeemedAmount = null;
                result.ConsistencyError ??= "Có dấu thời gian thanh toán nhưng chưa đủ bằng chứng thu tiền/điểm; cần đối soát.";
            }
        }
        return result;
    }
}
