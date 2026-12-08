using Microsoft.AspNetCore.Mvc.ViewFeatures;
namespace KD_Restaurant.Services;

// Persist a resource key, never the translated text. The Order ID is the checkout boundary.
public static class BookingVnpayNotice
{
    public static string Key(int orderId)=>"BookingCheckoutNotice:"+orderId;
    public static void Set(ITempDataDictionary temp,int orderId,bool canRetry)=>temp[Key(orderId)]=canRetry?"Booking.VnpayCancelled":"Booking.VnpayUnverified";
    public static string? Take(ITempDataDictionary temp,int orderId,bool completed)
    {
        var code=temp[Key(orderId)] as string;
        return !completed&&code is "Booking.VnpayCancelled" or "Booking.VnpayUnverified"?code:null;
    }
    public static void ClearLegacy(ITempDataDictionary temp)
    {
        // Remove only the old unscoped VNPAY navigation notice. Other financial errors remain visible.
        if(temp.Peek("PaymentError") is string value&&value is
            "Giao dịch VNPAY đã được xác minh không thành công. Vui lòng chọn lại phương thức và xác nhận." or
            "The VNPAY transaction was verified as unsuccessful. Please choose a payment method and confirm." or
            "Giao dịch VNPAY chưa được xác minh kết quả. Chưa thể thanh toán lại hoặc đổi phương thức." or
            "The VNPAY result is not yet verified. You cannot pay again or change methods yet.")temp.Remove("PaymentError");
    }
}
