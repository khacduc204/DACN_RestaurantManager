using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Services;

// Evidence policy shared by the UI/POST guard and the post-cancellation financial classification.
public static class BookingLedgerCancellation
{
    public static bool TerminalUnpaid(tblOrder order,IReadOnlyList<OrderPayment> rows,IReadOnlyList<VnpayPayment> evidence)
    {
        if(rows.Count==0)return true;
        var summary=PaymentLedgerSummary.Calculate(order,rows,providerEvidence:evidence);
        if(!summary.Verified||summary.Confirmed!=0||summary.Held!=0||order.PaymentTime.HasValue||order.TotalCost.HasValue||order.PointsEarned.GetValueOrDefault()!=0)return false;
        foreach(var row in rows)
        {
            if(row.Status is not(LedgerStatus.Failed or LedgerStatus.Cancelled)||row.ConfirmedAtUtc.HasValue||row.IsDisputed||row.RefundedAtUtc.HasValue)return false;
            if(row.PaymentProvider==LedgerProvider.Vnpay)
            {
                var attempt=evidence.SingleOrDefault(v=>v.OrderPaymentId==row.Id);
                if(attempt==null||!VnpayStore.Matches(row,attempt)||attempt.ReviewReason!=null||attempt.TransactionStatus!="02"||
                    attempt.ResponseCode is not("00" or "09" or "10" or "11" or "12" or "13" or "24" or "51" or "65" or "75" or "79"))return false;
            }
            else if(row.PaymentProvider!=LedgerProvider.None||!row.ClosedAtUtc.HasValue||!row.ReconciledAtUtc.HasValue||
                row.ClosedAtUtc<row.CreatedAtUtc||row.ReconciledAtUtc<row.CreatedAtUtc)return false;
        }
        return true;
    }
    public static async Task<bool> AllowedAsync(KDContext db,IReadOnlyCollection<tblOrder> orders)
    {
        if(!await PaymentLedgerStore.AvailableAsync(db))return false;
        var ids=orders.Select(o=>o.IdOrder).ToArray();
        var rows=await db.OrderPayments.AsNoTracking().Where(p=>ids.Contains(p.IdOrder)).ToListAsync();
        if(rows.Count==0)return true;
        var evidence=await VnpayStore.EvidenceAsync(db,rows);
        if(!orders.All(o=>TerminalUnpaid(o,rows.Where(p=>p.IdOrder==o.IdOrder).ToArray(),evidence)))return false;
        if(rows.Any(p=>p.PaymentProvider==LedgerProvider.Vnpay))
        {
            if(!await VnpayRefundStore.AvailableAsync(db)||await db.VnpayRefunds.AnyAsync(r=>ids.Contains(r.IdOrder)))return false;
        }
        return !await db.OrderPaymentAdjustments.AnyAsync(a=>ids.Contains(a.IdOrder));
    }
}
