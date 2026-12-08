namespace KD_Restaurant.Models;

// Immutable request snapshot. Never persist credentials, signatures or raw callbacks.
public class tblMomoPayment
{
    public long Id { get; set; }
    public int IdOrder { get; set; }
    public string PartnerCode { get; set; } = string.Empty;
    public string RequestId { get; set; } = string.Empty;
    public string MomoOrderId { get; set; } = string.Empty;
    public string OrderInfo { get; set; } = string.Empty;
    public string ExtraData { get; set; } = string.Empty;
    public string PaymentMethod { get; set; } = string.Empty;
    public long Amount { get; set; }
    public int OrderTotal { get; set; }
    public int RedeemPoints { get; set; }
    public int RedeemAmount { get; set; }
    public MomoPaymentState State { get; set; }
    public long? TransId { get; set; }
    public int? ResultCode { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
    public string? PayUrl { get; set; }
    public tblOrder Order { get; set; } = null!;
}

// Explicit values preserve rows written by the original migration. No schema change required.
public enum MomoPaymentState
{
    Pending = 0, Succeeded = 1, Failed = 2,
    PaymentReceived = 3, NeedsReview = 4
}
