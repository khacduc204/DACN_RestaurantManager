using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KD_Restaurant.Services;

public sealed partial class VnpayRefundService(KDContext db,AccessControl access,IVnpayRefundClient client,IOptions<VnpayOptions> options,
    IOptions<PaymentLedgerOptions> ledger,TimeProvider clock)
{
    private DateTime Now=>clock.GetUtcNow().UtcDateTime;
    private async Task<(VnpayPayment Payment,OrderPayment Receipt,tblOrder Order,int Actor)> AuthorizedAsync(ClaimsPrincipal caller,Guid paymentId,bool write)
    {
        if(!ledger.Value.Enabled||!options.Value.Enabled||options.Value.Environment!="Sandbox"||write&&!options.Value.RefundEnabled)throw new UnauthorizedAccessException();
        if(!await access.RouteAsync(caller,"VnpayTransactions",write?"Refund":"Details"))throw new UnauthorizedAccessException();
        var branches=await access.BranchesAsync(caller);
        var identity=await (from v in db.VnpayPayments join o in db.tblOrder on v.IdOrder equals o.IdOrder
            where v.Id==paymentId&&branches.Any(b=>b.IdBranch==(o.OrderType==OrderType.Delivery?o.Delivery!.IdBranch:o.Booking.IdBranch)) select new{v.IdOrder,o.IdBooking}).SingleOrDefaultAsync()??throw new UnauthorizedAccessException();
        if(write){if(identity.IdBooking is int bid)await PaymentTransaction.LockBookingAsync(db,bid);await PaymentTransaction.LockOrderAsync(db,identity.IdOrder);}
        var vnpay=await db.VnpayPayments.SingleAsync(v=>v.Id==paymentId);var receipt=await db.OrderPayments.SingleAsync(p=>p.Id==vnpay.OrderPaymentId);
        var order=await db.tblOrder.Include(o=>o.Booking).ThenInclude(b=>b.Branch).Include(o=>o.Delivery).ThenInclude(d=>d!.Branch).SingleAsync(o=>o.IdOrder==vnpay.IdOrder);
        if(write){await db.Entry(vnpay).ReloadAsync();await db.Entry(receipt).ReloadAsync();await db.Entry(order).ReloadAsync();if(order.Booking!=null)await db.Entry(order.Booking).ReloadAsync();}
        var branchId=OrderBusinessContext.Resolve(order).BranchId;
        if(!await branches.AnyAsync(b=>b.IdBranch==branchId))throw new UnauthorizedAccessException();
        return(vnpay,receipt,order,(await access.CurrentAsync(caller))!.IdUser);
    }
    public async Task<Guid> RefundAsync(ClaimsPrincipal caller,Guid paymentId,bool full,int amount,string reason,Guid requestKey,CancellationToken ct=default)
    {
        reason=reason?.Trim()??"";
        if(requestKey==Guid.Empty||reason.Length is <5 or >500||!full&&amount<=0)throw new OrderValueException("Nhập lý do 5–500 ký tự và số tiền hợp lệ.");
        if(!ledger.Value.Enabled||!options.Value.Enabled||!options.Value.RefundEnabled||options.Value.Environment!="Sandbox"||!await access.RouteAsync(caller,"VnpayTransactions","Refund"))throw new UnauthorizedAccessException();
        var scope=await access.BranchesAsync(caller);
        if(!await (from v in db.VnpayPayments join o in db.tblOrder on v.IdOrder equals o.IdOrder where v.Id==paymentId&&scope.Any(b=>b.IdBranch==(o.OrderType==OrderType.Delivery?o.Delivery!.IdBranch:o.Booking.IdBranch)) select v.Id).AnyAsync(ct))throw new UnauthorizedAccessException();
        // Fail closed before any reservation/provider call if proposal has not been applied.
        await VnpayRefundStore.RequireAsync(db);
        VnpayRefundClient.ValidateConfiguration(options);
        VnpayRefund request;VnpayPayment original;
        await using(var tx=await PaymentTransaction.BeginAsync(db))
        {
            var (p,receipt,order,actor)=await AuthorizedAsync(caller,paymentId,true);original=p;
            var prior=await db.VnpayRefunds.SingleOrDefaultAsync(r=>r.RequestKey==requestKey,ct);
            if(prior!=null)
            {
                if(prior.VnpayPaymentId!=paymentId||prior.ActorId!=actor||prior.Reason!=reason||prior.TransactionType!=(full?"02":"03")||!full&&prior.Amount!=amount)
                    throw new OrderValueException("Request đã dùng với nội dung khác.");
                await tx.CommitAsync(ct);return prior.Id; // Never resend on replay, timeout or Unknown.
            }
            var rows=await db.VnpayRefunds.Where(r=>r.VnpayPaymentId==paymentId).ToListAsync(ct);
            var balance=VnpayRefundBalance.Calculate(receipt.Amount,rows);
            if(order.OrderType==OrderType.Delivery&&balance.Held>0)throw new OrderValueException("Có Refund Pending/Unknown; cần đối soát trước, không gửi thêm yêu cầu.");
            AssertEligible(p,receipt,order,balance);
            if(await db.tblPointHistory.AnyAsync(h=>h.ReferenceId==order.IdOrder,ct))throw new OrderValueException("Order có lịch sử điểm; tạm chặn refund theo chính sách đã chốt.");
            if(await db.tblMomoPayment.AnyAsync(m=>m.IdOrder==order.IdOrder&&m.State!=MomoPaymentState.Failed,ct)||
                await db.VnpayPayments.AnyAsync(v=>v.IdOrder==order.IdOrder&&(v.State==VnpayState.Pending||v.State==VnpayState.Created||v.State==VnpayState.NeedsReview||v.ReviewReason!=null),ct)||
                await db.OrderPayments.AnyAsync(r=>r.IdOrder==order.IdOrder&&r.Id!=receipt.Id&&r.Status!=LedgerStatus.Failed&&r.Status!=LedgerStatus.Confirmed,ct))throw new OrderValueException("Order có khoản thu/giao dịch khác cần xử lý; không hoàn tự động.");
            var receiptRows=await db.OrderPayments.AsNoTracking().Where(r=>r.IdOrder==order.IdOrder).ToListAsync(ct);
            if(!PaymentLedgerSummary.Calculate(order,receiptRows,providerEvidence:await VnpayStore.EvidenceAsync(db,receiptRows)).FullyCollected)throw new OrderValueException("Tổng khoản thu chưa được xác minh đầy đủ.");
            var requested=full?receipt.Amount:amount;
            if(requested>balance.Available||full&&(balance.Refunded!=0||balance.Held!=0))throw new OrderValueException("Không đủ số tiền còn được hoàn; hoàn toàn phần chỉ dành cho giao dịch chưa hoàn trước đó.");
            request=new(){RequestKey=requestKey,RequestId=Guid.NewGuid().ToString("N"),VnpayPaymentId=p.Id,OrderPaymentId=receipt.Id,IdOrder=order.IdOrder,
                Amount=requested,CapturedSnapshot=receipt.Amount,TransactionType=full?"02":"03",Reason=reason,ActorId=actor,CreatedAtUtc=Now,State=VnpayRefundState.Pending};
            db.VnpayRefundTransitionId=request.Id;
            try
            {
                db.Add(request);db.Add(new VnpayRefundAudit{RefundId=request.Id,Fingerprint=Fingerprint("INTENT|"+request.Id),Outcome="RESERVED",RecordedAtUtc=Now});
                await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            }
            finally{db.VnpayRefundTransitionId=null;}
        }
        // Persisted intent is the reservation/send-once boundary. No HTTP under SQL locks.
        // Crash after intent or provider acceptance remains held; no automatic retry.
        VnpayRefundEvidence? result=null;
        try{result=await client.SendAsync(original,request,ct);}
        catch(Exception e)when(e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException){/* Unknown must hold capacity; never retry. */}
        await RecordAsync(request.Id,result);return request.Id;
    }
    public static void AssertEligible(VnpayPayment p,OrderPayment receipt,tblOrder order,VnpayRefundBalance balance)
    {
        if(!VnpayStore.Matches(receipt,p)||p.State!=VnpayState.Succeeded||receipt.Status!=LedgerStatus.Confirmed||receipt.PaymentProvider!=LedgerProvider.Vnpay||receipt.PaymentMethod!=LedgerMethod.Vnpay||
            receipt.IsDisputed||receipt.ClosedAtUtc!=null||receipt.ReconciledAtUtc!=null||receipt.RefundedAtUtc!=null||!order.PaymentTime.HasValue||order.HasVoidMarker||
            (order.OrderType==OrderType.Delivery?order.Delivery?.PaymentChoice!=DeliveryPaymentChoice.Vnpay||OrderBusinessContext.Branch(order)?.IsActive!=true:
                order.TimeOut!=null||order.Booking.Branch?.IsActive!=true||BookingOrderGuards.GetBookingLifecycle(order.Booking) is BookingLifecycle.Unknown or BookingLifecycle.Cancelled)||
            order.IdOrder!=p.IdOrder||p.IdOrder!=receipt.IdOrder||receipt.Amount>order.PayableAmount||balance.Available<=0)
            throw new OrderValueException("Receipt/Order chưa đủ bằng chứng hoặc đã khóa; không được hoàn VNPAY.");
        if(order.PointsEarned.GetValueOrDefault()!=0||order.PointsRedeemed.GetValueOrDefault()!=0||order.RedeemAmount.GetValueOrDefault()!=0)
            throw new OrderValueException("Order đã tích/đổi điểm; tạm chặn refund, giữ nguyên điểm và promotion.");
    }
    private async Task RecordAsync(Guid id,VnpayRefundEvidence? result)
    {
        var identity=await db.VnpayRefunds.AsNoTracking().Where(r=>r.Id==id).Select(r=>new{r.IdOrder,BookingId=db.tblOrder.Where(o=>o.IdOrder==r.IdOrder).Select(o=>o.IdBooking).Single()}).SingleAsync();
        await using var tx=await PaymentTransaction.BeginAsync(db);if(identity.BookingId is int bid)await PaymentTransaction.LockBookingAsync(db,bid);await PaymentTransaction.LockOrderAsync(db,identity.IdOrder);
        var r=await db.VnpayRefunds.SingleAsync(r=>r.Id==id);await db.Entry(r).ReloadAsync();
        if(r.State is VnpayRefundState.Succeeded or VnpayRefundState.Failed){await tx.CommitAsync();return;}
        if(result?.State==VnpayRefundState.Succeeded&&await db.VnpayRefunds.AnyAsync(x=>x.Id!=id&&x.ProviderTransactionNo==result.TransactionNo))result=null;
        r.State=result?.State??VnpayRefundState.Unknown;r.ResponseCode=result?.ResponseCode;r.TransactionStatus=result?.TransactionStatus;
        if(r.State==VnpayRefundState.Succeeded){r.ProviderTransactionNo=result!.TransactionNo;r.CompletedAtUtc=Now;}
        var fingerprint=result?.Fingerprint??Fingerprint("UNKNOWN|"+r.Id);
        db.VnpayRefundTransitionId=r.Id;
        try
        {
            if(!await db.VnpayRefundAudits.AnyAsync(a=>a.RefundId==r.Id&&a.Fingerprint==fingerprint))
                db.Add(new VnpayRefundAudit{RefundId=r.Id,Fingerprint=fingerprint,Outcome=r.State==VnpayRefundState.Succeeded?"SUCCEEDED":r.State.ToString().ToUpperInvariant(),AmountDelta=r.State==VnpayRefundState.Succeeded?-r.Amount:0,RecordedAtUtc=Now});
            await db.SaveChangesAsync();await tx.CommitAsync();
        }
        finally{db.VnpayRefundTransitionId=null;}
    }
    private static string Fingerprint(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
}
