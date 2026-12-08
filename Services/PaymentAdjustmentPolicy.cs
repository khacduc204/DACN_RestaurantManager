using KD_Restaurant.Models;

namespace KD_Restaurant.Services;

public sealed record PaymentAdjustmentDecision(bool Allowed,string Code,string Message,DateTime? DeadlineUtc,string? RemainingLabel);

public static class PaymentAdjustmentPolicy
{
    public static readonly TimeSpan Window=TimeSpan.FromMinutes(60);
    // GET hints and locked POST use exactly the same rule. UI hints are never a grant.
    public static PaymentAdjustmentDecision Evaluate(tblOrder order,OrderPayment payment,DateTime now,bool permission,bool paid,bool externalHold)
    {
        var deadline=payment.ConfirmedAtUtc?.Add(Window);
        var remaining=deadline.HasValue?(now>deadline?"Đã hết hạn điều chỉnh":$"Còn {Math.Max(0,Math.Floor((deadline.Value-now).TotalMinutes)):N0} phút {Math.Max(0,(deadline.Value-now).Seconds):N0} giây khi tải trang"):null;
        PaymentAdjustmentDecision Deny(string code,string message)=>new(false,code,message,deadline,remaining);
        if(!permission)return Deny("PERMISSION_DENIED","Không có quyền điều chỉnh phương thức thanh toán.");
        if(payment.PaymentProvider!=LedgerProvider.None||payment.PaymentMethod is not(LedgerMethod.Cash or LedgerMethod.BankTransfer))
            return Deny("METHOD_NOT_ALLOWED","Chỉ điều chỉnh receipt tiền mặt hoặc chuyển khoản; không điều chỉnh VNPAY/MoMo.");
        if(externalHold)return Deny("EXTERNAL_PAYMENT_HOLD","Order có giao dịch MoMo/VNPAY chưa rõ kết quả hoặc cần xem xét; không được điều chỉnh.");
        if(payment.Status!=LedgerStatus.Confirmed||payment.IsDisputed||payment.RefundedAtUtc.HasValue||payment.ReconciledAtUtc.HasValue||payment.ClosedAtUtc.HasValue)
            return Deny("PAYMENT_LOCKED","Khoản thu chưa xác nhận, bị khóa, có tranh chấp, hoàn tiền hoặc đã đối soát/đóng.");
        if(order.HasVoidMarker||order.TimeOut.HasValue||order.Booking?.Branch?.IsActive!=true||BookingOrderGuards.GetBookingLifecycle(order.Booking) is BookingLifecycle.Cancelled or BookingLifecycle.Unknown)
            return Deny("ORDER_LOCKED","Order hoặc Booking không còn đủ điều kiện điều chỉnh.");
        if(!payment.ConfirmedAtUtc.HasValue||now<payment.ConfirmedAtUtc)
            return Deny("CONFIRMATION_UNVERIFIED","Chưa xác minh được thời điểm ghi nhận receipt.");
        if(now>deadline)return Deny("WINDOW_EXPIRED","Đã quá 60 phút từ lần ghi nhận receipt gốc; không được điều chỉnh.");
        if(!paid)return Deny("PAID_UNVERIFIED","Order chưa có bằng chứng Paid đầy đủ; không được điều chỉnh.");
        return new(true,"ALLOWED","Chỉ đổi phân loại; biên nhận gốc và số tiền không đổi. Server kiểm tra lại khi gửi.",deadline,remaining);
    }
}
