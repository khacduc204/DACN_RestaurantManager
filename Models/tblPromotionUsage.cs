namespace KD_Restaurant.Models;

public enum PromotionUsageState : byte { Reserved = 0, Redeemed = 1, Released = 2 }

// Independent of the editable/deletable quote: released and redeemed history is retained.
public sealed class tblPromotionUsage
{
    public int IdOrder { get; set; }
    public int IdPromotion { get; set; }
    public int IdCustomer { get; set; }
    public PromotionUsageState State { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public tblOrder Order { get; set; } = null!;
    public tblPromotion Promotion { get; set; } = null!;
    public tblCustomer Customer { get; set; } = null!;
}
