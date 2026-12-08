namespace KD_Restaurant.Models;

public enum VnpayRefundState : byte { Pending=0, Unknown=1, Succeeded=2, Failed=3 }

public sealed class VnpayRefund
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RequestKey { get; set; }
    public string RequestId { get; set; } = "";
    public Guid VnpayPaymentId { get; set; }
    public Guid OrderPaymentId { get; set; }
    public int IdOrder { get; set; }
    public int Amount { get; set; }
    public int CapturedSnapshot { get; set; }
    public string TransactionType { get; set; } = "";
    public string Reason { get; set; } = "";
    public int ActorId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public VnpayRefundState State { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public string? ResponseCode { get; set; }
    public string? TransactionStatus { get; set; }
    public string? ProviderTransactionNo { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

// Append-only contra entries: AmountDelta is negative ONLY for an authenticated successful refund.
public sealed class VnpayRefundAudit
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RefundId { get; set; }
    public string Fingerprint { get; set; } = "";
    public string Outcome { get; set; } = "";
    public int AmountDelta { get; set; }
    public DateTime RecordedAtUtc { get; set; }
}
