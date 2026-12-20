namespace KD_Restaurant.ViewModels;

public class OrderMoneySummaryViewModel
{
    public int? OriginalAmount { get; set; }
    public int? GoodsAmount { get; set; }
    public int PromotionDiscountAmount { get; set; }
    public string? PromotionCode { get; set; }
    public DateTime? PromotionQuoteExpiresAtUtc { get; set; }
    public int? RedeemedAmount { get; set; }
    public int PreviewRedeemAmount { get; set; }
    public int? PayableAmount { get; set; }
    public long? RecordedAmount { get; set; }
    public long ReceiptAwaitingApplication { get; set; }
    public bool HasOutstanding { get; set; }
    public bool HasUnresolvedMomo { get; set; }
    public bool IsPaid { get; set; }
    public string? ConsistencyError { get; set; }
    public KD_Restaurant.Services.PaymentLedgerSummary? Ledger { get; set; }
}
