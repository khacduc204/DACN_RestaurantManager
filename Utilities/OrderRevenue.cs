using KD_Restaurant.Models;

namespace KD_Restaurant.Utilities;

public static class OrderRevenue
{
    // Reports use recorded receipts/cash, never a gross-total fallback or a second discount deduction.
    public static long? RecordedAmount(tblOrder order, IEnumerable<tblMomoPayment> payments)
    {
        if (!order.PaymentTime.HasValue || order.HasVoidMarker) return null;
        var receipts = payments.Where(p => p.IdOrder == order.IdOrder && p.State == MomoPaymentState.Succeeded &&
            p.TransId > 0 && KD_Restaurant.Services.Models.MomoResultCodes.IsSuccess(p.ResultCode) && p.Amount > 0)
            .GroupBy(p => (p.PartnerCode, p.TransId)).Select(g => g.First()).ToList();
        if (receipts.Count > 0) return receipts.Sum(p => p.Amount);
        if (order.PaymentMethod == "Tiền mặt" && order.TotalCost is >= 0) return order.TotalCost.Value;
        if (order.PaymentMethod == "Điểm thành viên" && order.PayableAmount == 0 && order.PointsRedeemed > 0) return 0;
        return null;
    }
}
