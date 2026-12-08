namespace KD_Restaurant.Models;

public sealed class tblBookingConfirmation
{
    public int BookingId { get; set; }
    public int FirstTableId { get; set; }
    public int ConfirmedByUserId { get; set; }
    public DateTime ConfirmedAtUtc { get; set; }
}
public enum RefundDemoState : byte { PendingDemo=0, ProcessedDemo=1, NotEligible=2 }
public sealed class tblBookingRefundRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int BookingId { get; set; }
    public long MomoPaymentId { get; set; }
    public long RequestedAmount { get; set; }
    public long CapturedAmountSnapshot { get; set; }
    public DateTime RequestedAtUtc { get; set; }
    public int? RequestedByUserId { get; set; }
    public byte RequestSource { get; set; }
    public byte[]? GuestGrantFingerprint { get; set; }
    public RefundDemoState Status { get; set; }
    public DateTime? ProcessedAtUtc { get; set; }
    public int? ProcessedByUserId { get; set; }
    public string? Note { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
public enum BookingEmailEvent : byte { AssignedConfirmation=1, Cancellation=2 }
public enum OutboxState : byte { Pending=0, Sending=1, Sent=2, Failed=3, NeedsReview=4, Suppressed=5 }
public sealed class tblBookingEmailOutbox
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int BookingId { get; set; }
    public BookingEmailEvent EventType { get; set; }
    public string Recipient { get; set; } = "";
    public string Subject { get; set; } = "";
    public string HtmlBody { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public OutboxState Status { get; set; }
    public int AttemptCount { get; set; }
    public DateTime? LastAttemptAtUtc { get; set; }
    public DateTime? SentAtUtc { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
    public string? LastErrorCode { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
