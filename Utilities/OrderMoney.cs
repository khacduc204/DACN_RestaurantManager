using KD_Restaurant.Models;

namespace KD_Restaurant.Utilities;

// Limits come from the existing SQL int columns, not a restaurant quantity policy.
public static class OrderMoney
{
    public static int CatalogPrice(int price, int? priceSale) => NonNegative(priceSale > 0 ? priceSale.Value : price);
    public static int SnapshotPrice(int? snapshot, tblMenuItem? item) => snapshot.HasValue
        ? NonNegative(snapshot.Value)
        : throw new OrderValueException("Thiếu đơn giá đã chốt; không được định giá lại từ danh mục hiện tại.");

    public static int NonNegative(int amount) => amount >= 0 ? amount : throw new OrderValueException("Giá trị tiền không được âm.");
    public static int Product(int count, int unitPrice)
    {
        if (count < 0 || unitPrice < 0) throw new OrderValueException("Số lượng hoặc đơn giá không hợp lệ.");
        var amount = (long)count * unitPrice;
        return amount <= int.MaxValue ? (int)amount : throw new OrderValueException("Thành tiền vượt giới hạn lưu trữ.");
    }
    public static int Line(int quantity, int unitPrice)
    {
        if (quantity <= 0) throw new OrderValueException("Số lượng phải lớn hơn 0.");
        return Product(quantity, unitPrice);
    }
    public static int Sum(IEnumerable<int> amounts)
    {
        long total = 0;
        foreach (var amount in amounts)
        {
            total += NonNegative(amount);
            if (total > int.MaxValue) throw new OrderValueException("Tổng tiền vượt giới hạn lưu trữ.");
        }
        return (int)total;
    }
    public static int CartTotal(IEnumerable<CartItem> cart)
    {
        var lines = cart.ToList();
        var total = Sum(lines.Select(item => item != null && ((item.IdMenuItem > 0 && item.IdCombo == null) || (item.IdMenuItem == 0 && item.IdCombo > 0))
            ? Line(item.Quantity, item.Price) : throw new OrderValueException("Dòng giỏ hàng không hợp lệ.")));
        Sum(lines.Where(d => d.OriginalPrice.HasValue).Select(d => Line(d.Quantity, d.OriginalPrice!.Value)));
        return total;
    }
    public static int DetailTotal(IEnumerable<tblOrder_detail> details) => Sum(details.Select(d =>
    {
        if (d.Quantity.GetValueOrDefault() <= 0) throw new OrderValueException("Số lượng trong đơn không hợp lệ.");
        if (d.PriceSale.HasValue && Line(d.Quantity!.Value, d.PriceSale.Value) != d.Amount)
            throw new OrderValueException("Thành tiền không khớp giá bán đã chốt.");
        return NonNegative(d.Amount);
    }));
    public static int CartOriginalTotal(IEnumerable<CartItem> cart) => Sum(cart.Select(d =>
        Line(d.Quantity, d.OriginalPrice ?? throw new OrderValueException("Giỏ hàng thiếu snapshot giá gốc. Vui lòng xóa dòng cũ và thêm lại món."))));

    public static (int Sale, int Original) Totals(IEnumerable<tblOrder_detail> details)
    {
        var lines = details.ToList();
        foreach (var line in lines)
        {
            var amount = Line(line.Quantity.GetValueOrDefault(), SnapshotPrice(line.PriceSale, null));
            if (amount != line.Amount) throw new OrderValueException("Thành tiền chi tiết không khớp số lượng và giá bán đã chốt.");
        }
        return (Sum(lines.Select(d => d.Amount)), Sum(lines.Select(d => Line(d.Quantity!.Value,
            d.OriginalPrice ?? throw new OrderValueException("Chưa xác định được snapshot giá gốc của đơn lịch sử; cần kiểm tra trước khi thanh toán.")))));
    }

    // Never repairs headers. Call only after the Order lock, within the settlement/edit transaction.
    public static void AssertInvariant(tblOrder order, IEnumerable<tblOrder_detail> details, int redeemUnit)
    {
        if (order.PointsEarned < 0) throw new OrderValueException("Điểm tích lũy trên đơn không hợp lệ.");
        var totals = Totals(details);
        if (order.TotalAmount != totals.Sale || order.OriginalAmount != totals.Original)
            throw new OrderValueException("Tổng tiền trên đơn không khớp chi tiết hoặc tổng giá gốc đã chốt; cần đối soát.");
        PromotionMoney.AssertSnapshot(order,details);
        DeliveryMoney.AssertKind(order);
        if(order.OrderType==OrderType.Delivery)DeliveryMoney.AssertSnapshot(order);
        AssertRedemption(order, totals.Sale, redeemUnit);
    }
    public static void AssertRedemption(tblOrder order, int saleTotal, int redeemUnit)
    {
        var points = order.PointsRedeemed.GetValueOrDefault();
        var redeem = order.RedeemAmount.GetValueOrDefault();
        var afterPromotion = Payable(saleTotal, 0, order.PromotionDiscountAmount);
        if (redeem != Product(points, redeemUnit) || redeem > afterPromotion)
            throw new OrderValueException("Số tiền giảm bằng điểm không khớp điểm sử dụng hoặc vượt giá trị đơn.");
        _ = Payable(saleTotal, redeem, order.PromotionDiscountAmount,order.DeliveryFeeAmount);
    }
    public static int Payable(int total, int redeem, int promotionDiscount = 0,int deliveryFee = 0)
    {
        var amount=Math.Max((long)NonNegative(total)-NonNegative(promotionDiscount)-NonNegative(redeem)+NonNegative(deliveryFee),0L);
        return amount<=int.MaxValue?(int)amount:throw new OrderValueException("Tổng phải thu vượt giới hạn lưu trữ.");
    }
}

public sealed class OrderValueException(string message) : InvalidOperationException(message);
