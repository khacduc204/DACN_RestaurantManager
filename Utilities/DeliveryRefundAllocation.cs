namespace KD_Restaurant.Utilities;

// Deterministic cumulative allocation; receipts remain immutable. Goods are refunded
// first, delivery fee last. Each delta is derived from cumulative verified refunds.
public static class DeliveryRefundAllocation
{
    public static (long Goods,long Fee) Calculate(long captured,long fee,long refunded)
    {
        if(captured<0||fee<0||fee>captured||refunded<0||refunded>captured)throw new OrderValueException("Phân bổ hoàn tiền không khớp khoản thu.");
        var goods=Math.Min(refunded,captured-fee);return(goods,refunded-goods);
    }
}
