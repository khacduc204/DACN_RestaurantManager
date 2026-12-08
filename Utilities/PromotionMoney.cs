using KD_Restaurant.Models;

namespace KD_Restaurant.Utilities;

public static class PromotionMoney
{
    public static int Eligible(tblOrder order, byte scope) => Eligible(order.tblOrder_detail,scope);
    public static int Eligible(IEnumerable<tblOrder_detail> lines, byte scope)
    {
        if(scope is <1 or >3)throw new OrderValueException("Invalid promotion product scope.");
        return OrderMoney.Sum(lines.Where(d=>scope==3||(scope==2?d.IdCombo.HasValue:!d.IdCombo.HasValue)).Select(d=>d.Amount));
    }
    public static int Discount(int subtotal, PromotionDiscountType type, decimal? percent,
        int? fixedAmount, int minimum, int? cap, int? orderSubtotal = null)
    {
        if (subtotal <= 0 || minimum < 0 || subtotal < minimum || cap is <= 0)
            throw new OrderValueException("Đơn không đủ điều kiện khuyến mãi.");
        int discount;
        switch (type)
        {
            case PromotionDiscountType.Percentage when percent is > 0 and <= 100 &&
                decimal.Round(percent.Value, 2) == percent && fixedAmount == null:
                discount = (int)decimal.Floor((long)subtotal * percent.Value / 100m);
                if (cap.HasValue) discount = Math.Min(discount, cap.Value);
                break;
            case PromotionDiscountType.FixedAmount when fixedAmount > 0 && percent == null && cap == null:
                discount = Math.Min(fixedAmount.Value, subtotal);
                break;
            default:
                throw new OrderValueException("Quy tắc khuyến mãi không hợp lệ.");
        }
        // V1 has no free-order settlement method. Paying the remainder with points is still supported.
        if (discount <= 0 || (discount >= subtotal && (!orderSubtotal.HasValue || orderSubtotal.Value <= subtotal)))
            throw new OrderValueException("Khuyến mãi phải giảm ít nhất 1 đồng và nhỏ hơn tiền món.");
        return discount;
    }

    public static void AssertSnapshot(tblOrder order, IEnumerable<tblOrder_detail>? details = null)
    {
        var p = order.Promotion;
        if (p == null) return; // Existing Orders without a promotion keep their original calculation.
        if (p.IdOrder != order.IdOrder || p.IdPromotion <= 0 || p.IdBranchSnapshot <= 0 ||
            string.IsNullOrWhiteSpace(p.PromotionCodeSnapshot) || string.IsNullOrWhiteSpace(p.PromotionNameSnapshot) ||
            (p.ProductScopeSnapshot is <1 or >3) || p.EligibleAmount > order.TotalAmount ||
            p.OrderTypeScopeSnapshot is <1 or >3 || p.OrderTypeScopeSnapshot!=3&&p.OrderTypeScopeSnapshot!=(byte)order.OrderType ||
            (order.OrderType==OrderType.Delivery&&(order.Delivery==null||p.IdBranchSnapshot!=order.Delivery.IdBranch)) ||
            ((details!=null||order.tblOrder_detail.Count>0) && p.EligibleAmount!=Eligible(details??order.tblOrder_detail,p.ProductScopeSnapshot)) || p.QuoteExpiresAtUtc <= p.AppliedAtUtc ||
            p.ConfirmedAtUtc < p.AppliedAtUtc || p.ConfirmedAtUtc >= p.QuoteExpiresAtUtc ||
            (order.Booking != null && p.IdBranchSnapshot != order.Booking.IdBranch) ||
            (order.PaymentTime.HasValue && !p.ConfirmedAtUtc.HasValue) ||
            p.DiscountAmount != Discount(p.EligibleAmount, p.DiscountTypeSnapshot, p.PercentValueSnapshot,
                p.FixedAmountSnapshot, p.MinOrderAmountSnapshot, p.MaxDiscountAmountSnapshot, order.TotalAmount))
            throw new OrderValueException("Snapshot khuyến mãi không khớp đơn; cần kiểm tra trước khi thanh toán.");
    }

    public static void ConfirmForPayment(tblOrder order, DateTime nowUtc, bool acceptFrozenQuote = false)
    {
        AssertSnapshot(order);
        if (order.Promotion is not { } p) return;
        if (acceptFrozenQuote && p.ConfirmedAtUtc.HasValue) return;
        if (nowUtc < p.AppliedAtUtc || nowUtc >= p.QuoteExpiresAtUtc)
            throw new OrderValueException("Báo giá khuyến mãi đã hết hạn. Vui lòng áp dụng lại và xác nhận số tiền mới.");
        p.ConfirmedAtUtc = nowUtc;
    }

    // The deployed MoMo schema already stores gross total, points reduction and actual request amount.
    // Their difference is an immutable snapshot of the promotion amount; no new SQL column is needed.
    public static bool MatchesPayment(tblMomoPayment payment, tblOrder order) =>
        payment.OrderTotal == order.TotalAmount && payment.RedeemPoints == order.PointsRedeemed.GetValueOrDefault() &&
        payment.RedeemAmount == order.RedeemAmount.GetValueOrDefault() && payment.Amount == order.PayableAmount &&
        (long)payment.OrderTotal - payment.RedeemAmount - payment.Amount == order.PromotionDiscountAmount &&
        (order.Promotion == null || order.Promotion.ConfirmedAtUtc.HasValue);
}
