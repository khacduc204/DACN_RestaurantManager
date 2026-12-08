using KD_Restaurant.Models;

namespace KD_Restaurant.Services;

public sealed record PaymentLedgerSummary(int Payable,long Confirmed,long Held,long Available,bool Verified,bool FullyCollected,
    IReadOnlyList<OrderPayment> Payments,IReadOnlyList<OrderPaymentAdjustment> Adjustments)
{
    public OrderReadiness Readiness { get; init; } = OrderReadiness.Unknown;
    public IReadOnlyDictionary<Guid,PaymentAdjustmentDecision> AdjustmentOptions { get; init; } = new Dictionary<Guid,PaymentAdjustmentDecision>();
    public long Remaining=>Payable-Confirmed;
    public static PaymentLedgerSummary Calculate(tblOrder order,IReadOnlyList<OrderPayment> rows,IReadOnlyList<OrderPaymentAdjustment>? audit=null,IReadOnlyList<VnpayPayment>? providerEvidence=null)
    {
        var p=order.PayableAmount;
        var valid=rows.Count>0&&rows.All(r=>r.IdOrder==order.IdOrder&&r.Amount>0&&r.Currency=="VND"&&Enum.IsDefined(r.Status)&&
            ((r.PaymentProvider==LedgerProvider.None&&r.PaymentMethod is LedgerMethod.Cash or LedgerMethod.BankTransfer)||
                (r.PaymentProvider==LedgerProvider.Vnpay&&r.PaymentMethod==LedgerMethod.Vnpay&&providerEvidence?.Count(v=>VnpayStore.Matches(r,v))==1))&&
            r.GoodsSnapshot==order.TotalAmount&&r.PromotionSnapshot==order.PromotionDiscountAmount&&r.RedeemSnapshot==order.RedeemAmount.GetValueOrDefault()&&
            r.PointsSnapshot==order.PointsRedeemed.GetValueOrDefault()&&r.DeliveryFeeSnapshot==order.DeliveryFeeAmount&&r.PayableSnapshot==p&&r.ActorId>0&&r.CreatedAtUtc!=default&&
            !r.IsDisputed&&!r.RefundedAtUtc.HasValue&&
            (r.Status!=LedgerStatus.Confirmed||(r.ConfirmedAtUtc.HasValue&&r.ConfirmedAtUtc>=r.CreatedAtUtc))&&
            (r.PaymentMethod!=LedgerMethod.BankTransfer||!string.IsNullOrWhiteSpace(r.Evidence)));
        var c=rows.Where(r=>r.Status==LedgerStatus.Confirmed).Sum(r=>(long)r.Amount);
        var h=rows.Where(r=>r.Status is LedgerStatus.Pending or LedgerStatus.NeedsReview or LedgerStatus.ReceivedUnallocated).Sum(r=>(long)r.Amount);
        valid=valid&&c+h<=p;
        return new(p,c,h,(long)p-c-h,valid,valid&&c==p&&h==0,rows,audit??[]);
    }
}
