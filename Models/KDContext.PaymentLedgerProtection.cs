using KD_Restaurant.Services;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Models;

public partial class KDContext
{
    private async Task ProtectLedgerAsync()
    {
        ChangeTracker.DetectChanges();
        foreach(var b in ChangeTracker.Entries<tblBooking>().Where(e=>e.State is EntityState.Added or EntityState.Modified))
        {
            if(b.State==EntityState.Modified&&(b.Property(x=>x.CheckoutRequestKey).IsModified||b.Property(x=>x.CheckoutCompleted).OriginalValue&&!b.Entity.CheckoutCompleted))
                throw new InvalidOperationException("Mã Checkout bất biến; Booking đã hoàn tất không thể trở lại bản nháp.");
            if(!b.Entity.CheckoutCompleted&&(b.Entity.IdTable.HasValue||b.Entity.ServiceStartedAtUtc.HasValue||b.Entity.ServiceEndedAtUtc.HasValue||b.Entity.IdStatus!=1))
                throw new InvalidOperationException("Checkout chưa hoàn tất; không được vận hành bàn.");
        }
        await ProtectDeliveryAsync();
        ProtectVnpayRefunds();
        foreach(var e in ChangeTracker.Entries<OrderPayment>().Where(e=>e.State==EntityState.Modified))
            if((e.Property(p=>p.Status).IsModified||e.Property(p=>p.ConfirmedAtUtc).IsModified)&&
                (VnpayTransitionPaymentId!=e.Entity.Id||e.Entity.PaymentProvider!=LedgerProvider.Vnpay||e.Entity.PaymentMethod!=LedgerMethod.Vnpay))
                throw new InvalidOperationException("Chỉ IPN VNPAY đã xác minh được chuyển trạng thái khoản thu provider.");
        if(ChangeTracker.Entries<VnpayIpnEvent>().Any(e=>e.State is EntityState.Modified or EntityState.Deleted)||
            ChangeTracker.Entries<VnpayPayment>().Any(e=>e.State==EntityState.Deleted||e.State==EntityState.Modified&&VnpayTransitionPaymentId!=e.Entity.OrderPaymentId))
            throw new InvalidOperationException("VNPAY metadata/audit chỉ được xử lý bởi service IPN.");
        if(ChangeTracker.Entries<OrderPaymentAdjustment>().Any(e=>e.State is EntityState.Modified or EntityState.Deleted)||
            ChangeTracker.Entries<OrderPayment>().Any(e=>e.State==EntityState.Deleted))
            throw new InvalidOperationException("Payment receipt/audit không được xóa hoặc ghi đè.");
        var protectedFields=new[]{"IdCustomer","IdBooking","OrderType","DeliveryFeeAmount","TotalAmount","OriginalAmount","RedeemAmount","PointsRedeemed","PointsEarned",
            "TotalCost","PaymentMethod","PaymentTime","Status","TimeOut","VoidedAtUtc","VoidedByUserId","VoidReason"};
        var orderIds=ChangeTracker.Entries<tblOrder>().Where(e=>e.State==EntityState.Deleted||
            e.State==EntityState.Modified&&protectedFields.Any(p=>e.Property(p).IsModified&&!((e.Entity.IdOrder==LedgerCheckoutMethodOrderId&&p=="PaymentMethod")||(LedgerCustomerCancellationOrderIds.Contains(e.Entity.IdOrder)&&p is "VoidedAtUtc" or "VoidedByUserId" or "VoidReason")))).Select(e=>e.Entity.IdOrder)
            .Concat(ChangeTracker.Entries<tblOrder_detail>().Where(e=>e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).Select(e=>e.Entity.IdOrder))
            .Concat(ChangeTracker.Entries<tblOrder_detail>().Where(e=>e.State is EntityState.Modified or EntityState.Deleted).Select(e=>e.Property(p=>p.IdOrder).OriginalValue))
            .Concat(ChangeTracker.Entries<tblOrderPromotion>().Where(e=>e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).Select(e=>e.Entity.IdOrder))
            .Where(id=>id>0&&id!=LedgerSettlementOrderId).Distinct().ToArray();
        if(orderIds.Length>0&&await PaymentLedgerStore.AvailableAsync(this)&&await OrderPayments.AnyAsync(p=>orderIds.Contains(p.IdOrder)))
            throw new InvalidOperationException("Đơn thuộc Payment Ledger; không được thay tiền/món/chứng từ qua writer legacy.");
    }
}
