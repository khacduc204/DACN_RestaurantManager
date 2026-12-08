namespace KD_Restaurant.Models;

// Historical values are independent of later changes to the promotion catalog.
public class tblOrderPromotion
{
    public int IdOrder { get; set; }
    public byte ProductScopeSnapshot { get; set; } = 1;
    public byte OrderTypeScopeSnapshot { get; set; } = 1;
    public int IdPromotion { get; set; }
    public int IdBranchSnapshot { get; set; }
    public string PromotionCodeSnapshot { get; set; } = string.Empty;
    public string PromotionNameSnapshot { get; set; } = string.Empty;
    public PromotionDiscountType DiscountTypeSnapshot { get; set; }
    public decimal? PercentValueSnapshot { get; set; }
    public int? FixedAmountSnapshot { get; set; }
    public int MinOrderAmountSnapshot { get; set; }
    public int? MaxDiscountAmountSnapshot { get; set; }
    public int EligibleAmount { get; set; }
    public int DiscountAmount { get; set; }
    public DateTime AppliedAtUtc { get; set; }
    public DateTime QuoteExpiresAtUtc { get; set; }
    public DateTime? ConfirmedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = null!;

    public virtual tblOrder Order { get; set; } = null!;
    public virtual tblPromotion Promotion { get; set; } = null!;
    public virtual tblBranch BranchSnapshot { get; set; } = null!;
}
