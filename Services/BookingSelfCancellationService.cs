using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
namespace KD_Restaurant.Services;

public sealed class BookingSelfCancellationService(KDContext db,MomoSettlementService settlement,IOptions<BookingWorkflowOptions> options)
{
    public const string AssignedMessage="Đặt bàn đã được nhà hàng xác nhận và xếp bàn. Bạn không thể tự hủy trực tiếp trên hệ thống. Vui lòng liên hệ nhà hàng.";
    // Compatibility for existing callers; all decisions come from the same policy.
    public async Task<string?> DenialAsync(tblBooking booking) => (await EvaluateAsync(booking)).Message;
    public async Task<BookingSelfCancelDecision> EvaluateAsync(tblBooking booking)
    {
        if(!booking.CheckoutCompleted)return Deny("CHECKOUT_INCOMPLETE","Vui lòng tiếp tục tại Checkout; chưa có đặt bàn chính thức.");
        var o=options.Value;
        if(!o.SelfCancelEnabled)
            return Deny("FEATURE_DISABLED", "Chức năng tự hủy hiện chưa được bật. Vui lòng liên hệ nhà hàng.");
        if(o.LegacyBookingHighWatermark is not >=0)
            return Deny("CONFIGURATION_UNVERIFIED", "Chưa xác minh được cấu hình tự hủy. Vui lòng liên hệ nhà hàng.");
        if(booking.IdBooking<=o.LegacyBookingHighWatermark)
            return Deny("LEGACY_UNVERIFIED", "Đặt bàn lịch sử chưa đủ căn cứ để tự hủy. Vui lòng liên hệ nhà hàng.");
        var confirmation=await db.BookingConfirmations.AsNoTracking().SingleOrDefaultAsync(c=>c.BookingId==booking.IdBooking);
        if(confirmation!=null)
        {
            // FirstTableId is historical: a transfer or a cleared current table does not undo confirmation.
            if(confirmation.ConfirmedAtUtc==default ||
                !await db.tblUser.AnyAsync(u=>u.IdUser==confirmation.ConfirmedByUserId) ||
                !await db.tblTables.AnyAsync(t=>t.IdTable==confirmation.FirstTableId&&t.Area!=null&&t.Area.IdBranch==booking.IdBranch))
                return Deny("EVIDENCE_INCONSISTENT", "Chứng từ xác nhận cần nhà hàng kiểm tra. Bạn chưa thể tự hủy.");
            return Deny("CONFIRMED", AssignedMessage);
        }
        if(booking.IdTable.HasValue)
            return Deny("ASSIGNMENT_UNVERIFIED", "Đặt bàn đã có thông tin bàn nhưng chưa đủ chứng từ xác nhận. Vui lòng liên hệ nhà hàng để kiểm tra.");
        if(BookingOrderGuards.GetBookingLifecycle(booking)!=BookingLifecycle.Reserved||booking.ServiceStartedAtUtc.HasValue||booking.ServiceEndedAtUtc.HasValue||
            booking.PrePayment.GetValueOrDefault()!=0||booking.Branch?.IsActive!=true)return Deny("INVALID_LIFECYCLE", "Đặt bàn không còn đủ điều kiện tự hủy. Vui lòng liên hệ nhà hàng.");
        if(await db.BookingCancellations.AnyAsync(a=>a.BookingId==booking.IdBooking))return Deny("ALREADY_CANCELLED", "Đặt bàn đã có lịch sử hủy.");
        var orders=await db.tblOrder.AsNoTracking().Include(x=>x.tblOrder_detail).Where(x=>x.IdBooking==booking.IdBooking).ToListAsync();
        if(orders.Any(x=>x.IdOrder is 3043 or 4043))return Deny("PROTECTED_ORDER", "Đơn lịch sử được bảo vệ; vui lòng liên hệ nhà hàng.");
        var ids=orders.Select(x=>x.IdOrder).ToArray();
        if(await PaymentLedgerStore.AvailableAsync(db)&&await db.OrderPayments.AnyAsync(p=>ids.Contains(p.IdOrder))&&
            (!await BookingLedgerCancellation.AllowedAsync(db,orders)||await db.BookingRefundRequests.AnyAsync(r=>r.BookingId==booking.IdBooking)))
            return Deny("LEDGER_REQUIRES_REVIEW","Đặt bàn có lịch sử khoản thu; nhà hàng cần xử lý theo Payment Ledger.");
        if(orders.Count>0&&!await settlement.PaymentStoreAvailableAsync())return Deny("PAYMENT_STORE_UNVERIFIED", "Chưa xác minh được dữ liệu thanh toán.");
        var payments=await db.tblMomoPayment.AsNoTracking().Where(p=>ids.Contains(p.IdOrder)).ToListAsync();
        var pointOrders=await db.tblPointHistory.AsNoTracking().Where(p=>p.ReferenceId.HasValue&&ids.Contains(p.ReferenceId.Value)).Select(p=>p.ReferenceId!.Value).Distinct().ToListAsync();
        if(await TenderStore.AvailableAsync(db)&&await db.PaymentTenders.AnyAsync(t=>ids.Contains(t.IdOrder)))return Deny("TENDER_REQUIRES_REVIEW", "Khoản thu chưa thuộc quy trình tự hủy online.");
        foreach(var order in orders)
        {
            if(order.IdCustomer!=booking.IdCustomer||order.IdTable.HasValue||order.HasVoidMarker||order.TimeIn.HasValue||order.TimeOut.HasValue||order.Status is not(null or 1))return Deny("ORDER_INCONSISTENT", "Liên kết hoặc trạng thái Order cần nhà hàng kiểm tra.");
            try{OrderMoney.AssertInvariant(order,order.tblOrder_detail,settlement.RedeemUnitVnd);}catch(OrderValueException){return Deny("MONEY_INCONSISTENT", "Snapshot tiền chưa nhất quán.");}
            var attempts=payments.Where(p=>p.IdOrder==order.IdOrder).ToArray();
            if(attempts.Any(p=>p.State==MomoPaymentState.Failed&&(p.TransId.HasValue||!Services.Models.MomoResultCodes.IsFinalFailure(p.ResultCode))))return Deny("FAILURE_UNVERIFIED", "Chưa xác minh được giao dịch thất bại cuối cùng.");
            var live=attempts.Where(p=>p.State!=MomoPaymentState.Failed).ToArray();
            if(live.Length>1)return Deny("MULTIPLE_PAYMENTS", "Có nhiều giao dịch chưa đủ bằng chứng để tự hủy.");
            if(live.Length==0)
            {
                if(order.PaymentTime.HasValue||order.TotalCost.HasValue||pointOrders.Contains(order.IdOrder)||order.PointsEarned.GetValueOrDefault()!=0)return Deny("FINANCIAL_ACTIVITY", "Khoản thu hoặc điểm cần nhà hàng xử lý.");
            }
            else if(live[0].State==MomoPaymentState.Pending)
            {
                var p=live[0];
                if(p.TransId.HasValue||p.CompletedAt.HasValue||p.ResultCode.HasValue&&Services.Models.MomoResultCodes.IsFinalFailure(p.ResultCode)||
                    order.PaymentTime.HasValue||order.TotalCost.HasValue||pointOrders.Contains(order.IdOrder)||order.PointsEarned.GetValueOrDefault()!=0||
                    p.Amount!=order.PayableAmount||p.OrderTotal!=order.TotalAmount||p.RedeemPoints!=order.PointsRedeemed.GetValueOrDefault()||p.RedeemAmount!=order.RedeemAmount.GetValueOrDefault())return Deny("PENDING_INCONSISTENT", "Giao dịch Pending không còn thuần hoặc không khớp snapshot.");
            }
            else
            {
                if(!BookingWorkflowJournal.ReceiptMatches(live[0],order))return Deny("RECEIPT_UNVERIFIED", "Chưa đủ bằng chứng tiền đã nhận thực tế.");
                if(live[0].State==MomoPaymentState.Succeeded&&!order.PaymentTime.HasValue)return Deny("SETTLEMENT_INCONSISTENT", "Receipt thành công chưa khớp settlement Order.");
                if(live[0].State==MomoPaymentState.Succeeded)
                {
                    var evidence=(await BookingFinancialEvidence.ReadAsync(db,settlement,booking,[order]))[order.IdOrder];
                    if(BookingOrderGuards.GetOrderReadiness(evidence)!=OrderReadiness.Paid)return Deny("POINTS_INCONSISTENT", "Settlement/điểm của khoản thu chưa khớp chứng từ.");
                }
                if(live[0].State!=MomoPaymentState.Succeeded&&(order.PaymentTime.HasValue||order.TotalCost.HasValue||pointOrders.Contains(order.IdOrder)))return Deny("UNSETTLED_RECEIPT_INCONSISTENT", "Receipt chưa áp dụng nhưng Order đã có dấu tài chính.");
                if(await db.tblMomoPayment.AnyAsync(p=>p.PartnerCode==live[0].PartnerCode&&p.TransId==live[0].TransId&&p.Id!=live[0].Id))return Deny("DUPLICATE_RECEIPT", "Có biên nhận trùng cần nhà hàng xử lý.");
            }
        }
        return new("ALLOWED", null);
    }
    private static BookingSelfCancelDecision Deny(string code,string message)=>new(code,message);
    public async Task<bool> CancelAsync(ClaimsPrincipal caller,int bookingId)
    {
        if(caller.Identity?.IsAuthenticated!=true||!int.TryParse(caller.FindFirstValue(ClaimTypes.NameIdentifier),out var actor))throw new UnauthorizedAccessException();
        await using var tx=await PaymentTransaction.BeginAsync(db);
        await PaymentTransaction.LockBookingAsync(db,bookingId);
        var booking=await BookingAccess.Own(db,caller).Include(b=>b.Branch).Include(b=>b.Customer).SingleOrDefaultAsync(b=>b.IdBooking==bookingId)
            ??throw new UnauthorizedAccessException();
        // Replay is read-only: only a matching customer audit can count as this user's completion.
        if(!booking.isActive&&booking.IdStatus==3&&await db.BookingCancellations.AnyAsync(a=>a.BookingId==bookingId&&a.CancelledByUserId==actor&&a.Reason==BookingWorkflowJournal.CustomerReason))
            return await db.BookingRefundRequests.AnyAsync(r=>r.BookingId==bookingId);
        await PaymentTransaction.LockBookingOrdersAsync(db,bookingId);
        var decision=await EvaluateAsync(booking);if(!decision.Allowed)throw new BookingSelfCancelDeniedException(decision);
        var orders=await db.tblOrder.Include(o=>o.tblOrder_detail).Where(o=>o.IdBooking==bookingId).ToListAsync();
        if(booking.IdCustomer.HasValue)await PaymentTransaction.LockCardAsync(db,booking.IdCustomer.Value);
        var ids=orders.Select(o=>o.IdOrder).ToArray();
        var payments=await db.tblMomoPayment.Where(p=>ids.Contains(p.IdOrder)).ToListAsync();
        var journal=new BookingWorkflowJournal(db);var now=DateTime.UtcNow;var refund=false;
        // The policy was re-read under Booking/Order locks; grant only exact Void-audit fields,
        // never receipt, money, points or provider transitions.
        if(await PaymentLedgerStore.AvailableAsync(db))
            foreach(var id in await db.OrderPayments.Where(p=>ids.Contains(p.IdOrder)).Select(p=>p.IdOrder).Distinct().ToListAsync())db.LedgerCustomerCancellationOrderIds.Add(id);
        try
        {
        foreach(var order in orders)
        {
            var receipt=payments.SingleOrDefault(p=>p.IdOrder==order.IdOrder&&p.State!=MomoPaymentState.Failed);
            if(receipt!=null&&BookingWorkflowJournal.ReceiptMatches(receipt,order)){await journal.EnsureRefundAsync(booking,order,receipt,actor);refund=true;}
            if(!order.PaymentTime.HasValue)
            {
                order.VoidedAtUtc=now;order.VoidedByUserId=actor;order.VoidReason=BookingWorkflowJournal.CustomerReason;
                db.tblOrder_cancelled.Add(new(){IdOrder=order.IdOrder,CancelledBy=actor,CancelledTime=BookingSchedule.VietnamTime(now),Description=BookingWorkflowJournal.CustomerReason});
            }
        }
        booking.isActive=false;booking.IdStatus=3;
        db.BookingCancellations.Add(new(){BookingId=bookingId,CancelledByUserId=actor,CancelledAtUtc=now,Reason=BookingWorkflowJournal.CustomerReason});
        await journal.EnqueueAsync(booking,BookingEmailEvent.Cancellation,null,refund);
        await db.SaveChangesAsync();
        foreach(var order in orders)await new PromotionUsageService(db,settlement).ReleaseAsync(order.IdOrder);
        await db.SaveChangesAsync();await tx.CommitAsync();return refund;
        }
        finally{db.LedgerCustomerCancellationOrderIds.Clear();}
    }
}
