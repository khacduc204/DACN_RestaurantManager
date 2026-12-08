namespace KD_Restaurant.Models;

public enum LedgerMethod : byte { Cash=0, BankTransfer=1, Vnpay=2 }
public enum LedgerProvider : byte { None=0, Vnpay=1 }
public enum LedgerStatus : byte { Pending=0, Confirmed=1, Failed=2, Cancelled=3, NeedsReview=4, ReceivedUnallocated=5 }

public sealed class OrderPayment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int IdOrder { get; set; }
    public Guid RequestIdempotencyKey { get; set; }
    public LedgerMethod PaymentMethod { get; set; }
    public LedgerProvider PaymentProvider { get; set; }
    public LedgerStatus Status { get; set; }
    public int Amount { get; set; }
    public string Currency { get; set; } = "VND";
    public int GoodsSnapshot { get; set; }
    public int DeliveryFeeSnapshot { get; set; }
    public int PromotionSnapshot { get; set; }
    public int RedeemSnapshot { get; set; }
    public int PointsSnapshot { get; set; }
    public int PayableSnapshot { get; set; }
    public int ActorId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ConfirmedAtUtc { get; set; }
    public string? Evidence { get; set; }
    public bool IsDisputed { get; set; }
    public DateTime? RefundedAtUtc { get; set; }
    public DateTime? ReconciledAtUtc { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public tblOrder Order { get; set; } = null!;
}

public sealed class OrderPaymentAdjustment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid IdOrderPayment { get; set; }
    public int IdOrder { get; set; }
    public Guid RequestIdempotencyKey { get; set; }
    public int Revision { get; set; }
    public LedgerMethod BeforeMethod { get; set; }
    public LedgerMethod AfterMethod { get; set; }
    public int Amount { get; set; }
    public int ActorId { get; set; }
    public DateTime AdjustedAtUtc { get; set; }
    public DateTime OriginalConfirmedAtUtc { get; set; }
    public string Reason { get; set; } = "";
    public string Evidence { get; set; } = "";
    public OrderPayment Payment { get; set; } = null!;
}
