namespace KD_Restaurant.Models;

public enum VnpayState : byte { Created, Pending, Succeeded, Failed, Expired, NeedsReview }

public sealed class VnpayPayment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderPaymentId { get; set; }
    public int IdOrder { get; set; }
    // Legacy SQL name: online customer actor, or employee initiator for immutable COUNTER_VNPAY receipt evidence.
    public int CustomerUserId { get; set; }
    public string TxnRef { get; set; } = "";
    public string TmnCode { get; set; } = "";
    public string Environment { get; set; } = "Sandbox";
    public string OrderInfo { get; set; } = "";
    public string? TransactionNo { get; set; }
    public int Amount { get; set; }
    public string Currency { get; set; } = "VND";
    public VnpayState State { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? ConfirmedAtUtc { get; set; }
    // Legacy SQL name: first authenticated provider evidence received (IPN or QueryDR).
    // QueryDR provenance is retained by QUERYDR_ outcomes in the existing append-only audit.
    public DateTime? IpnReceivedAtUtc { get; set; }
    public string? ResponseCode { get; set; }
    public string? TransactionStatus { get; set; }
    public string? ReviewReason { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public OrderPayment Payment { get; set; } = null!;
}

// Authenticated provider evidence only; QueryDR uses QUERYDR_ outcomes. Legacy table name retained.
// Never raw query, secret, signature or bank/card data.
public sealed class VnpayIpnEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VnpayPaymentId { get; set; }
    public string Fingerprint { get; set; } = "";
    public long AmountMinor { get; set; }
    public string? TransactionNo { get; set; }
    public string ResponseCode { get; set; } = "";
    public string TransactionStatus { get; set; } = "";
    public DateTime ReceivedAtUtc { get; set; }
    public string Outcome { get; set; } = "";
}
