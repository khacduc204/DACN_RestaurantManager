using KD_Restaurant.Models;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public static class TenderReadModels
{
    // Only call after authorizing this persisted Order's branch. No writes or inferred receipts.
    public static async Task<PaymentDeskViewModel?> SummaryAsync(KDContext db, tblOrder order, DateTime nowUtc)
    {
        if (!await TenderStore.AvailableAsync(db)) return null;
        var rows = await db.PaymentTenders.AsNoTracking().Where(p => p.IdOrder == order.IdOrder).OrderBy(p => p.CreatedAtUtc).ToListAsync();
        if (rows.Count == 0) return null;
        return new PaymentDeskViewModel { OrderId = order.IdOrder, Goods = order.TotalAmount ?? 0,
            Promotion = order.PromotionDiscountAmount, Redeem = order.RedeemAmount ?? 0, Payable = order.PayableAmount,
            Ready = true, NowUtc = nowUtc, Payments = rows,
            Adjustments = await db.PaymentMethodAdjustments.AsNoTracking().Where(a => a.IdOrder == order.IdOrder).OrderBy(a => a.CreatedAtUtc).ToListAsync() };
    }
}
