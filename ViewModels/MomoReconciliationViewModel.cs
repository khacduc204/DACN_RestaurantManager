namespace KD_Restaurant.ViewModels;

public class MomoReconciliationViewModel
{
    public bool Available { get; set; }
    public int Total { get; set; }
    public List<MomoReconciliationRow> Payments { get; set; } = new();
}

public class MomoReconciliationRow
{
    public long Id { get; set; }
    public int OrderId { get; set; }
    public long Amount { get; set; }
    public int RedeemPoints { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}
