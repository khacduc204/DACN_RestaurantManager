namespace KD_Restaurant.Models;

public enum TenderMethod : byte { Cash = 0, AtmTest = 1 }
public enum TenderState : byte { Pending = 0, Succeeded = 1, Failed = 2, Cancelled = 3, NeedsReview = 4 }

// Immutable money/provenance. Only the state of a Pending simulation can be resolved.
public sealed class tblPaymentTender
{
    public Guid Id { get; set; }
    public int IdOrder { get; set; }
    public Guid RequestKey { get; set; }
    public string Reference { get; set; } = "";
    public TenderMethod Method { get; set; }
    public TenderState State { get; set; }
    public bool IsTest { get; set; }
    public int Amount { get; set; }
    public int GoodsSnapshot { get; set; }
    public int PromotionSnapshot { get; set; }
    public int RedeemSnapshot { get; set; }
    public int PointsSnapshot { get; set; }
    public int PayableSnapshot { get; set; }
    public int CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? SucceededAtUtc { get; set; }
    public DateTime? RefundedAtUtc { get; set; }
    public bool IsDisputed { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public tblOrder Order { get; set; } = null!;
    public tblUser Actor { get; set; } = null!;
}

// Append only accounting classification; never changes the receipt or issued invoice.
public sealed class tblPaymentMethodAdjustment
{
    public Guid Id { get; set; }
    public Guid PaymentId { get; set; }
    public int IdOrder { get; set; }
    public Guid RequestKey { get; set; }
    public int Revision { get; set; }
    public TenderMethod BeforeMethod { get; set; }
    public TenderMethod AfterMethod { get; set; }
    public int Amount { get; set; }
    public int ActorId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string Reason { get; set; } = "";
    public string? EvidenceReference { get; set; }
    public TenderState BeforeState { get; set; }
    public TenderState AfterState { get; set; }
    public tblPaymentTender Payment { get; set; } = null!;
    public tblOrder Order { get; set; } = null!;
    public tblUser Actor { get; set; } = null!;
}
