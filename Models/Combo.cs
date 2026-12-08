namespace KD_Restaurant.Models;

public sealed class tblCombo
{
    public int IdCombo { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Image { get; set; }
    public int Price { get; set; }
    public byte OrderTypeScope { get; set; } = 3;
    public bool IsActive { get; set; } = true;
    public bool ApplyToAllBranches { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public ICollection<tblComboItem> Items { get; set; } = new List<tblComboItem>();
    public ICollection<tblComboBranch> Branches { get; set; } = new List<tblComboBranch>();
}
public sealed class tblComboItem
{
    public int IdCombo { get; set; }
    public int IdMenuItem { get; set; }
    public int Quantity { get; set; }
    public tblCombo Combo { get; set; } = null!;
    public tblMenuItem MenuItem { get; set; } = null!;
}
public sealed class tblComboBranch
{
    public int IdCombo { get; set; }
    public int IdBranch { get; set; }
    public tblCombo Combo { get; set; } = null!;
    public tblBranch Branch { get; set; } = null!;
}
public sealed class tblOrderComboComponent
{
    public int OrderDetailId { get; set; }
    public int IdMenuItem { get; set; }
    public string MenuItemNameSnapshot { get; set; } = "";
    public int QuantityPerCombo { get; set; }
    public decimal? UnitCostSnapshot { get; set; }
    public tblOrder_detail OrderDetail { get; set; } = null!;
}
