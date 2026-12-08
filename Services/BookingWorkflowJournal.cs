using System.Net.Mail;
using System.Text.Encodings.Web;
using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Services;

public sealed class BookingWorkflowJournal(KDContext db)
{
    public const string CustomerReason = "[Khách tự hủy] Hủy trước khi nhà hàng xác nhận xếp bàn.";
    public async Task ConfirmAsync(tblBooking booking,tblTable table,int actor,bool previouslyAssigned=false)
    {
        RequireTransaction();
        if(!booking.CheckoutCompleted)throw new InvalidOperationException("Checkout chưa hoàn tất; không tạo confirmation/email.");
        if(await db.BookingConfirmations.AnyAsync(x=>x.BookingId==booking.IdBooking))return;
        // An assigned legacy Booking without a journal has no provable first-assignment
        // time. A repeated assignment/transfer must not manufacture that history.
        if(previouslyAssigned)return;
        if(!booking.isActive || booking.IdTable!=table.IdTable || table.Area?.IdBranch!=booking.IdBranch)
            throw new InvalidOperationException("Bàn xác nhận không hợp lệ.");
        db.BookingConfirmations.Add(new(){BookingId=booking.IdBooking,FirstTableId=table.IdTable,ConfirmedByUserId=actor,ConfirmedAtUtc=DateTime.UtcNow});
        await EnqueueAsync(booking,BookingEmailEvent.AssignedConfirmation,table.TableName,false);
    }
    public async Task EnqueueAsync(tblBooking booking,BookingEmailEvent kind,string? table,bool refund)
    {
        RequireTransaction();
        if(!booking.CheckoutCompleted)throw new InvalidOperationException("Checkout chưa hoàn tất; không tạo confirmation/email.");
        if(db.BookingEmailOutbox.Local.Any(x=>x.BookingId==booking.IdBooking&&x.EventType==kind)||
            await db.BookingEmailOutbox.AnyAsync(x=>x.BookingId==booking.IdBooking&&x.EventType==kind))return;
        var address=booking.Email?.Trim();
        // Retain a visible Failed event even for a missing/invalid address. Never pretend Sent.
        var valid=!string.IsNullOrWhiteSpace(address)&&address.Length<=254&&MailAddress.TryCreate(address,out _);
        string H(string? value)=>HtmlEncoder.Default.Encode(value??"Chưa cập nhật");
        var cancel=kind==BookingEmailEvent.Cancellation;
        var subject=cancel?$"[KD_Restaurant] Xác nhận hủy đặt bàn - Mã Booking #{booking.IdBooking}":$"[KD_Restaurant] Xác nhận đặt bàn thành công - Mã Booking #{booking.IdBooking}";
        DateTime? cancellationStamp=null;
        if(cancel)
        {
            cancellationStamp=db.BookingCancellations.Local.FirstOrDefault(a=>a.BookingId==booking.IdBooking)?.CancelledAtUtc
                ?? await db.BookingCancellations.AsNoTracking().Where(a=>a.BookingId==booking.IdBooking).Select(a=>(DateTime?)a.CancelledAtUtc).SingleOrDefaultAsync();
        }
        var body=$"<p>Kính gửi {H(booking.Customer?.FullName??"quý khách")},</p><p>"+
            (cancel?"Đặt bàn của quý khách đã được hủy.":"KD Restaurant xin xác nhận đặt bàn của quý khách đã được nhà hàng tiếp nhận và bố trí thành công.")+
            $"</p><ul><li>Mã đặt bàn: {booking.IdBooking}</li><li>Chi nhánh: {H(booking.Branch?.BranchName)}</li>"+
            $"<li>Ngày đến: {booking.BookingDate:dd/MM/yyyy}</li><li>Giờ đến: {H(booking.TimeSlot)}</li><li>Số khách: {booking.NumberGuests}</li>"+
            (cancel?"":$"<li>Bàn được bố trí: {H(table)}</li><li>Trạng thái: Đã xác nhận xếp bàn</li>")+
            (cancellationStamp.HasValue?$"<li>Thời điểm hủy: {KD_Restaurant.Utilities.BookingSchedule.VietnamTime(cancellationStamp.Value):dd/MM/yyyy HH:mm:ss} (giờ Việt Nam)</li>":"")+
            (!string.IsNullOrWhiteSpace(booking.Branch?.Address)?$"<li>Địa chỉ chi nhánh: {H(booking.Branch.Address)}</li>":"")+
            $"<li>Ghi chú: {H(booking.Note)}</li></ul>"+
            (cancel?(refund?"<p>Nhà hàng đã ghi nhận yêu cầu hoàn tiền demo cho khoản thanh toán của quý khách. Đây là trạng thái ghi nhận trong hệ thống thử nghiệm, không xác nhận tiền đã được chuyển hoàn về tài khoản ngân hàng.</p>":"<p>Giao dịch thanh toán chưa được xác nhận thành công hoặc chưa cần hoàn tiền; hệ thống không tạo yêu cầu hoàn tiền.</p>"):
            "<p>Nhà hàng rất mong được đón tiếp quý khách.</p>")+"<p>Nếu cần hỗ trợ, vui lòng liên hệ chi nhánh đã đặt bàn."+
            (!string.IsNullOrWhiteSpace(booking.Branch?.PhoneNumber)?$" Số điện thoại: {H(booking.Branch.PhoneNumber)}.":"")+"</p><p>Trân trọng,<br>KD_Restaurant</p>";
        body="<!doctype html><html lang=\"vi\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"></head>"+
            "<body style=\"margin:0;background:#f3f5f7;font-family:Arial,sans-serif;color:#263247;line-height:1.7\">"+
            "<div style=\"max-width:620px;margin:24px auto;background:#fff;border:1px solid #e1e6eb;border-radius:10px;overflow:hidden\">"+
            "<div style=\"padding:20px 24px;background:#263247;color:#fff;font-size:21px;font-weight:bold\">KD_Restaurant</div>"+
            $"<div style=\"padding:24px\"><h1 style=\"font-size:20px;margin:0 0 20px\">{(cancel?"Xác nhận hủy đặt bàn":"Xác nhận đặt bàn thành công")}</h1>"+body+
            "</div><div style=\"padding:14px 24px;border-top:1px solid #e1e6eb;font-size:12px;color:#657387\">Thông báo từ hệ thống KD_Restaurant. Vui lòng liên hệ chi nhánh khi cần hỗ trợ.</div></div></body></html>";
        db.BookingEmailOutbox.Add(new(){BookingId=booking.IdBooking,EventType=kind,Recipient=valid?address!:"",Subject=subject,HtmlBody=body,
            CreatedAtUtc=DateTime.UtcNow,Status=valid?OutboxState.Pending:OutboxState.Failed,LastErrorCode=valid?null:"INVALID_ADDRESS"});
    }
    public async Task EnsureRefundAsync(tblBooking booking,tblOrder order,tblMomoPayment payment,int? actor)
    {
        RequireTransaction();
        if(!ReceiptMatches(payment,order)||order.IdBooking!=booking.IdBooking||order.IdCustomer!=booking.IdCustomer)
            throw new InvalidOperationException("Biên nhận thanh toán chưa đủ bằng chứng hoàn tiền demo.");
        // Canonical receipt; a duplicated provider transaction cannot acquire a second request.
        var canonical=await db.tblMomoPayment.Where(p=>p.PartnerCode==payment.PartnerCode&&p.TransId==payment.TransId)
            .OrderBy(p=>p.Id).FirstAsync();
        if(canonical.Id!=payment.Id)throw new InvalidOperationException("Biên nhận trùng cần nhà hàng kiểm tra.");
        if(await db.BookingRefundRequests.AnyAsync(r=>r.MomoPaymentId==payment.Id)||db.BookingRefundRequests.Local.Any(r=>r.MomoPaymentId==payment.Id))return;
        db.BookingRefundRequests.Add(new(){BookingId=booking.IdBooking,MomoPaymentId=payment.Id,RequestedAmount=payment.Amount,
            CapturedAmountSnapshot=payment.Amount,RequestedAtUtc=DateTime.UtcNow,RequestedByUserId=actor,RequestSource=actor.HasValue?(byte)1:(byte)3});
    }
    public static bool ReceiptMatches(tblMomoPayment p,tblOrder o)=>
        p.IdOrder==o.IdOrder&&p.State is MomoPaymentState.Succeeded or MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview&&
        p.TransId>0&&p.CompletedAt.HasValue&&p.ResultCode is 0 or 9000&&p.Amount>0&&
        !string.IsNullOrWhiteSpace(p.PartnerCode)&&!string.IsNullOrWhiteSpace(p.RequestId)&&!string.IsNullOrWhiteSpace(p.MomoOrderId)&&
        p.PaymentMethod==o.PaymentMethod&&p.OrderTotal==o.TotalAmount&&p.RedeemPoints==o.PointsRedeemed.GetValueOrDefault()&&
        p.RedeemAmount==o.RedeemAmount.GetValueOrDefault()&&KD_Restaurant.Utilities.PromotionMoney.MatchesPayment(p,o)&&
        (o.Promotion==null||o.Promotion.ConfirmedAtUtc.HasValue);
    public async Task LateReceiptAsync(tblOrder order,tblMomoPayment payment)
    {
        if(order.IdOrder is 3043 or 4043)return; // Explicit protected historical exceptions.
        var booking=order.Booking;
        if(booking is not {isActive:false,IdStatus:3}||!await db.BookingCancellations.AnyAsync(a=>a.BookingId==booking.IdBooking&&a.Reason==CustomerReason))return;
        await EnsureRefundAsync(booking,order,payment,null);
    }
    private void RequireTransaction(){if(db.Database.IsRelational()&&db.Database.CurrentTransaction==null)throw new InvalidOperationException("Booking journal requires a transaction.");}
}
