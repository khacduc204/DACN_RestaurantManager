namespace KD_Restaurant.Models;

public class tblPromotionBranch
{
    public int IdPromotion { get; set; }
    public int IdBranch { get; set; }

    public virtual tblPromotion Promotion { get; set; } = null!;
    public virtual tblBranch Branch { get; set; } = null!;
}
