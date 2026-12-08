namespace KD_Restaurant.Models;

public enum PromotionDiscountType : byte
{
    Percentage = 1,
    FixedAmount = 2
}

public class tblPromotion
{
    public int IdPromotion { get; set; }
    public byte ProductScope { get; set; } = 1;
    public byte OrderTypeScope { get; set; } = 1;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public PromotionDiscountType DiscountType { get; set; }
    public decimal? PercentValue { get; set; }
    public int? FixedAmount { get; set; }
    public int MinOrderAmount { get; set; }
    public int? MaxDiscountAmount { get; set; }
    public int? MaxUsesPerCustomer { get; set; }
    public int? MaxTotalUses { get; set; }
    public bool ApplyToAllBranches { get; set; }
    public DateTime StartAtUtc { get; set; }
    public DateTime EndAtUtc { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = null!;

    public virtual ICollection<tblPromotionBranch> Branches { get; set; } = new HashSet<tblPromotionBranch>();
    public virtual ICollection<tblOrderPromotion> OrderPromotions { get; set; } = new HashSet<tblOrderPromotion>();
}
