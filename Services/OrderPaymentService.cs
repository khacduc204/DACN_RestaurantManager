using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KD_Restaurant.Services;

public sealed class OrderPaymentService(KDContext db,AccessControl access,MomoSettlementService settlement,
    IOptions<PaymentLedgerOptions> options,TimeProvider clock)
{
    public const string HeaderPrefix="Ledger / ";
    private DateTime Now=>clock.GetUtcNow().UtcDateTime;
    private async Task RequireEnabledAsync()
    {
        if(!options.Value.Enabled)throw new UnauthorizedAccessException("Payment Ledger chưa được kích hoạt.");
        if(!await PaymentLedgerStore.AvailableAsync(db))throw new OrderValueException("Chưa có schema Payment Ledger được duyệt.");
    }
    private async Task<(tblOrder Order,int Actor)> LockAuthorizedAsync(ClaimsPrincipal caller,int orderId,bool adjust)
    {
        if(!await access.RouteAsync(caller,"PaymentLedger",adjust?"Adjust":"Confirm"))throw new UnauthorizedAccessException();
        var branchScope=await access.BranchesAsync(caller);
        var identity=await db.tblOrder.AsNoTracking().Where(o=>o.IdOrder==orderId&&o.Booking!=null&&branchScope.Any(b=>b.IdBranch==o.Booking.IdBranch))
            .Select(o=>o.IdBooking).SingleOrDefaultAsync();
        if(!identity.HasValue)throw new UnauthorizedAccessException();
        await PaymentTransaction.LockBookingAsync(db,identity.Value);await PaymentTransaction.LockOrderAsync(db,orderId);
        var order=await db.tblOrder.Include(o=>o.Booking).ThenInclude(b=>b.Customer).Include(o=>o.Booking).ThenInclude(b=>b.Branch)
            .Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdOrder==orderId);
        await db.Entry(order).ReloadAsync();await db.Entry(order.Booking).ReloadAsync();
        if(!await branchScope.AnyAsync(b=>b.IdBranch==order.Booking.IdBranch)||order.Booking.Branch?.IsActive!=true)throw new UnauthorizedAccessException();
        return(order,(await access.CurrentAsync(caller))!.IdUser);
    }
    public async Task<Guid> ConfirmAsync(ClaimsPrincipal caller,int orderId,LedgerMethod method,int amount,
        Guid requestKey,bool receivedVerified,string? evidence)
    {
        await RequireEnabledAsync();
        if(method is not(LedgerMethod.Cash or LedgerMethod.BankTransfer)||amount<=0||requestKey==Guid.Empty||!receivedVerified||
            evidence?.Trim().Length>200||(method==LedgerMethod.BankTransfer&&string.IsNullOrWhiteSpace(evidence)))
            throw new OrderValueException("Phải xác nhận tiền thực nhận; chuyển khoản cần bằng chứng. VNPAY phải tạo QR và chờ xác minh từ cổng thanh toán.");
        await using var tx=await PaymentTransaction.BeginAsync(db);
        var(order,actor)=await LockAuthorizedAsync(caller,orderId,false);
        var prior=await db.OrderPayments.SingleOrDefaultAsync(p=>p.RequestIdempotencyKey==requestKey);
        if(prior!=null)
        {
            if(prior.IdOrder!=orderId||prior.ActorId!=actor||prior.Amount!=amount||prior.PaymentMethod!=method||prior.Evidence!=evidence?.Trim())
                throw new OrderValueException("Idempotency key đã dùng cho nội dung khác.");
            await tx.CommitAsync();return prior.Id;
        }
        if(order.PaymentTime.HasValue||MomoSettlementService.IsClosed(order)||order.Booking.PrePayment.GetValueOrDefault()!=0)
            throw new OrderValueException("Đơn đã thanh toán/đóng hoặc còn nghĩa vụ chưa xác minh.");
        // Manual collection does not introduce a new points-redemption policy.
        if(order.PointsRedeemed.GetValueOrDefault()!=0||order.RedeemAmount.GetValueOrDefault()!=0)
            throw new OrderValueException("Tiêu điểm online thuộc luồng hiện có; Phase 1 không chuyển sang khoản thu thủ công.");
        if(!await settlement.PaymentStoreAvailableAsync()||await db.tblMomoPayment.AnyAsync(p=>p.IdOrder==orderId)||
            (await TenderStore.AvailableAsync(db)&&await db.PaymentTenders.AnyAsync(p=>p.IdOrder==orderId))||
            await db.tblPointHistory.AnyAsync(p=>p.ReferenceId==orderId)||order.TotalCost.HasValue||order.PointsEarned.GetValueOrDefault()!=0)
            throw new OrderValueException("Có chứng từ legacy/demo/điểm; không được chuyển sang ledger.");
        if(order.PaymentMethod is "Tiền mặt" or "Điểm thành viên" or "Ví MoMo" or "MoMo" or "Thẻ ATM nội địa (qua MoMo)")
            throw new OrderValueException("Header legacy có dấu hiệu thanh toán; cần xác minh trước khi dùng ledger.");
        OrderMoney.AssertInvariant(order,order.tblOrder_detail,settlement.RedeemUnitVnd);
        if(order.tblOrder_detail.Count==0)throw new OrderValueException("Đơn chưa có món.");
        var rows=await db.OrderPayments.Where(p=>p.IdOrder==orderId).ToListAsync();
        var providerEvidence=await VnpayStore.EvidenceAsync(db,rows);
        var summary=PaymentLedgerSummary.Calculate(order,rows,providerEvidence:providerEvidence);
        if(rows.Count>0&&(!summary.Verified||summary.Held>0))throw new OrderValueException("Khoản thu đang chờ/không xác định hoặc snapshot không khớp.");
        if(amount>(rows.Count==0?order.PayableAmount:summary.Available))throw new OrderValueException("Số tiền vượt Available.");
        if(!rows.Any(p=>p.Status==LedgerStatus.Confirmed))await new PromotionUsageService(db,settlement).ReserveAsync(order);
        PromotionMoney.ConfirmForPayment(order,Now,acceptFrozenQuote:rows.Any(p=>p.Status==LedgerStatus.Confirmed));
        var payment=new OrderPayment{IdOrder=orderId,RequestIdempotencyKey=requestKey,PaymentMethod=method,PaymentProvider=LedgerProvider.None,
            Amount=amount,Status=LedgerStatus.Confirmed,ActorId=actor,CreatedAtUtc=Now,ConfirmedAtUtc=Now,Evidence=evidence?.Trim(),
            GoodsSnapshot=order.TotalAmount!.Value,DeliveryFeeSnapshot=order.DeliveryFeeAmount,PromotionSnapshot=order.PromotionDiscountAmount,RedeemSnapshot=order.RedeemAmount.GetValueOrDefault(),
            PointsSnapshot=order.PointsRedeemed.GetValueOrDefault(),PayableSnapshot=order.PayableAmount};
        db.OrderPayments.Add(payment);rows.Add(payment);await db.SaveChangesAsync();
        summary=PaymentLedgerSummary.Calculate(order,rows,providerEvidence:providerEvidence);
        if(summary.FullyCollected)
        {
            if(order.IdCustomer is int customerId)await PaymentTransaction.LockCardAsync(db,customerId);
            db.LedgerSettlementOrderId=orderId;
            try{await settlement.MarkOrderPaidAsync(order,HeaderPrefix+(rows.Where(r=>r.Status==LedgerStatus.Confirmed).Select(r=>r.PaymentMethod).Distinct().Count()>1?"Kết hợp":method==LedgerMethod.Cash?"Tiền mặt":"Chuyển khoản"),BookingSchedule.VietnamTime(Now));}
            finally{db.LedgerSettlementOrderId=null;}
        }
        await db.SaveChangesAsync();await tx.CommitAsync();return payment.Id;
    }
    public async Task<Guid> AdjustAsync(ClaimsPrincipal caller,int orderId,Guid paymentId,LedgerMethod method,int expectedRevision,
        Guid requestKey,string reason,string evidence)
    {
        await RequireEnabledAsync();
        if(method is not(LedgerMethod.Cash or LedgerMethod.BankTransfer)||expectedRevision<0||expectedRevision==int.MaxValue||requestKey==Guid.Empty||
            string.IsNullOrWhiteSpace(reason)||reason.Trim().Length>500||string.IsNullOrWhiteSpace(evidence)||evidence.Trim().Length>200)
            throw new OrderValueException("Điều chỉnh cần lý do/bằng chứng; không đổi phân loại thành VNPAY.");
        await using var tx=await PaymentTransaction.BeginAsync(db);var(order,actor)=await LockAuthorizedAsync(caller,orderId,true);
        var prior=await db.OrderPaymentAdjustments.SingleOrDefaultAsync(a=>a.RequestIdempotencyKey==requestKey);
        if(prior!=null)
        {
            if(prior.IdOrder!=orderId||prior.IdOrderPayment!=paymentId||prior.ActorId!=actor||prior.AfterMethod!=method||prior.Revision!=expectedRevision+1||prior.Reason!=reason.Trim()||prior.Evidence!=evidence.Trim())
                throw new OrderValueException("Idempotency key điều chỉnh đã dùng cho nội dung khác.");
            await tx.CommitAsync();return prior.Id;
        }
        var payment=await db.OrderPayments.SingleOrDefaultAsync(p=>p.Id==paymentId&&p.IdOrder==orderId)??throw new OrderValueException("Khoản thu không thuộc đơn.");
        var now=Now;
        var externalHold=await HasExternalAdjustmentHoldAsync(orderId);
        var proof=(await BookingFinancialEvidence.ReadAsync(db,settlement,order.Booking,[order]))[orderId];
        var decision=PaymentAdjustmentPolicy.Evaluate(order,payment,now,true,BookingOrderGuards.GetOrderReadiness(proof)==OrderReadiness.Paid,externalHold);
        if(!decision.Allowed)throw new OrderValueException(decision.Message);
        var last=await db.OrderPaymentAdjustments.Where(a=>a.IdOrderPayment==paymentId).OrderByDescending(a=>a.Revision).FirstOrDefaultAsync();
        if((last?.Revision??0)!=expectedRevision)throw new OrderValueException("Revision đã thay đổi; tải lại lịch sử.");
        var before=last?.AfterMethod??payment.PaymentMethod;if(before==method)throw new OrderValueException("Phương thức phải khác phân loại hiện tại.");
        var audit=new OrderPaymentAdjustment{IdOrderPayment=paymentId,IdOrder=orderId,RequestIdempotencyKey=requestKey,Revision=expectedRevision+1,
            BeforeMethod=before,AfterMethod=method,Amount=payment.Amount,ActorId=actor,AdjustedAtUtc=now,OriginalConfirmedAtUtc=payment.ConfirmedAtUtc!.Value,
            Reason=reason.Trim(),Evidence=evidence.Trim()};
        db.OrderPaymentAdjustments.Add(audit);await db.SaveChangesAsync();await tx.CommitAsync();return audit.Id;
    }
    public async Task<PaymentLedgerSummary?> ReadAsync(ClaimsPrincipal caller,int orderId)
    {
        if(!await access.RouteAsync(caller,"PaymentLedger","Index"))throw new UnauthorizedAccessException();
        var branches=await access.BranchesAsync(caller);
        var order=await db.tblOrder.AsNoTracking().Include(o=>o.Booking).ThenInclude(b=>b.Branch).Include(o=>o.tblOrder_detail).SingleOrDefaultAsync(o=>o.IdOrder==orderId&&branches.Any(b=>b.IdBranch==o.Booking.IdBranch))??throw new UnauthorizedAccessException();
        if(!await PaymentLedgerStore.IsLedgerAsync(db,orderId))return null;
        var rows=await db.OrderPayments.AsNoTracking().Where(p=>p.IdOrder==orderId).ToListAsync();
        var summary=PaymentLedgerSummary.Calculate(order,rows,
            await db.OrderPaymentAdjustments.AsNoTracking().Where(a=>a.IdOrder==orderId).OrderBy(a=>a.Revision).ToListAsync(),await VnpayStore.EvidenceAsync(db,rows));
        var proof=(await BookingFinancialEvidence.ReadAsync(db,settlement,order.Booking,[order]))[orderId];
        var readiness=BookingOrderGuards.GetOrderReadiness(proof);
        var permission=await access.RouteAsync(caller,"PaymentLedger","Adjust");
        var held=await HasExternalAdjustmentHoldAsync(orderId);var now=Now;
        return summary with{Verified=proof.FinancialDataVerified,Readiness=readiness,
            AdjustmentOptions=rows.ToDictionary(p=>p.Id,p=>PaymentAdjustmentPolicy.Evaluate(order,p,now,permission,readiness==OrderReadiness.Paid,held))};
    }
    private async Task<bool> HasExternalAdjustmentHoldAsync(int orderId)
    {
        if(await VnpayRefundStore.AvailableAsync(db)&&await db.VnpayRefunds.AnyAsync(r=>r.IdOrder==orderId&&r.State!=VnpayRefundState.Failed))return true;
        if(!await settlement.PaymentStoreAvailableAsync())throw new OrderValueException("Chưa xác minh được giao dịch MoMo của Order.");
        if(await db.tblMomoPayment.AnyAsync(p=>p.IdOrder==orderId&&(p.State==MomoPaymentState.Pending||p.State==MomoPaymentState.NeedsReview||p.State==MomoPaymentState.PaymentReceived)))return true;
        return await VnpayStore.AvailableAsync(db)&&await db.VnpayPayments.AnyAsync(p=>p.IdOrder==orderId&&
            (p.State==VnpayState.Created||p.State==VnpayState.Pending||p.State==VnpayState.NeedsReview||p.ReviewReason!=null));
    }
}
