using KD_Restaurant.Models;
namespace KD_Restaurant.ViewModels;
public sealed class PaymentDeskViewModel
{
    public int OrderId { get; set; }
    public bool Ready { get; set; }
    public bool CanAdjust { get; set; }
    public DateTime NowUtc { get; set; }
    public int Goods { get; set; }
    public int Promotion { get; set; }
    public int Redeem { get; set; }
    public int Payable { get; set; }
    public long Received => Payments.Where(p => p.State == TenderState.Succeeded).Sum(p => (long)p.Amount);
    public long Remaining => Math.Max(0, Payable - Received);
    public List<tblPaymentTender> Payments { get; set; } = [];
    public List<tblPaymentMethodAdjustment> Adjustments { get; set; } = [];
    public bool Paid { get; set; }
    public bool ReviewRequired { get; set; }
    public bool Locked => Paid || ReviewRequired || Payments.Any(p => p.State is TenderState.Pending or TenderState.NeedsReview);
    public Guid RequestKey { get; set; } = Guid.NewGuid();
    public static string Method(TenderMethod method) => method == TenderMethod.Cash ? "Tiền mặt (mô phỏng)" : "ATM TEST";
}
