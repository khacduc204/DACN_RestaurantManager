using KD_Restaurant.Models;
namespace KD_Restaurant.Utilities;
public static class DeliveryMoney
{
    public static int Fee(int flatFee,int? freeThreshold,int goodsAfterPromotion)
    {
        OrderMoney.NonNegative(flatFee);OrderMoney.NonNegative(goodsAfterPromotion);
        if(freeThreshold<0)throw new OrderValueException("Ngưỡng miễn phí giao không hợp lệ.");
        return freeThreshold.HasValue&&goodsAfterPromotion>=freeThreshold.Value?0:flatFee;
    }
    public static int Quote(tblBranchDeliverySetting setting,int goods,int promotion)
    {
        if(!setting.IsEnabled||promotion<0||promotion>goods)throw new OrderValueException("Chi nhánh chưa nhận giao hàng hoặc tiền món không hợp lệ.");
        return Fee(setting.FlatFee,setting.FreeShippingThreshold,goods-promotion);
    }
    public static int EarnBase(tblOrder order)=>OrderMoney.Payable(order.TotalAmount??0,order.RedeemAmount??0,order.PromotionDiscountAmount);
    public static void AssertKind(tblOrder order)
    {
        if(!Enum.IsDefined(order.OrderType)||order.DeliveryFeeAmount<0||
            order.OrderType==OrderType.DineIn&&(order.DeliveryFeeAmount!=0||order.Delivery!=null)||
            order.OrderType==OrderType.Delivery&&(order.IdBooking.HasValue||order.Booking!=null||order.IdTable.HasValue))
            throw new OrderValueException("Loại đơn/phí giao hàng không nhất quán. Không tạo Booking giả.");
    }
    public static void AssertSnapshot(tblOrder order)
    {
        AssertKind(order);
        var d=order.Delivery??throw new OrderValueException("Thiếu thông tin giao hàng.");
        if(order.OrderType!=OrderType.Delivery||d.IdOrder!=order.IdOrder||d.IdBranch<=0||
            !Enum.IsDefined(d.Mode)||!Enum.IsDefined(d.State)||!Enum.IsDefined(d.PaymentChoice)||
            (d.Mode==DeliveryMode.Scheduled)!=d.ScheduledForUtc.HasValue||
            string.IsNullOrWhiteSpace(d.RecipientName)||string.IsNullOrWhiteSpace(d.Phone)||string.IsNullOrWhiteSpace(d.Address)||
            d.FeeBasisSnapshot!=order.AmountAfterPromotion||
            order.DeliveryFeeAmount!=Fee(d.FlatFeeSnapshot,d.FreeShippingThresholdSnapshot,d.FeeBasisSnapshot))
            throw new OrderValueException("Snapshot giao hàng không khớp Order.");
    }
}
