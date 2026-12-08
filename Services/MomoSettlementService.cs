using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.Services.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KD_Restaurant.Services;

public class MomoSettlementService(KDContext context, IMomoPaymentService momo, IMembershipService membership,
    ILogger<MomoSettlementService>? logger = null, IWebHostEnvironment? environment = null)
{
    internal bool DevelopmentDemoExceptionsEnabled => environment?.IsDevelopment() == true;
    public int RedeemUnitVnd => membership.RedeemUnitVnd;
    public async Task<bool> PaymentStoreAvailableAsync()
    {
        if (!context.Database.IsSqlServer()) return true;
        var connection = context.Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened) await context.Database.OpenConnectionAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = "SELECT CASE WHEN OBJECT_ID(N'[dbo].[tblMomoPayment]', N'U') IS NULL THEN 0 ELSE 1 END";
            return Convert.ToInt32(await command.ExecuteScalarAsync()) == 1;
        }
        finally { if (opened) await context.Database.CloseConnectionAsync(); }
    }

    public static bool IsClosed(tblOrder order) =>
        !BookingOrderGuards.CanEditBooking(BookingOrderGuards.GetBookingLifecycle(order.Booking)) ||
        order.Booking?.ServiceEndedAtUtc.HasValue == true || order.TimeOut.HasValue || order.HasVoidMarker;

    public async Task<bool> HasOutstandingAsync(int orderId) => await PaymentStoreAvailableAsync() &&
        await context.tblMomoPayment.AnyAsync(p => p.IdOrder == orderId &&
            ((p.State == MomoPaymentState.Failed && p.TransId.HasValue) ||
             (p.State != MomoPaymentState.Failed && (p.State != MomoPaymentState.Succeeded || p.Order.PaymentTime == null))));

    public static bool Matches(tblMomoPayment payment, MomoCallbackModel callback) =>
        payment.PartnerCode == callback.PartnerCode && payment.RequestId == callback.RequestId &&
        payment.MomoOrderId == callback.OrderId && payment.Amount == callback.Amount &&
        payment.OrderInfo == callback.OrderInfo && payment.ExtraData == callback.ExtraData && callback.OrderType == "momo_wallet";

    public async Task<tblMomoPayment?> FindVerifiedAsync(MomoCallbackModel callback)
    {
        if (!momo.ValidateCallback(callback) || !await PaymentStoreAvailableAsync()) return null;
        var payment = await context.tblMomoPayment.AsNoTracking().SingleOrDefaultAsync(p => p.MomoOrderId == callback.OrderId);
        return payment != null && Matches(payment, callback) &&
            (!payment.TransId.HasValue || payment.TransId == callback.TransId) ? payment : null;
    }

    public async Task<bool> ProcessAsync(MomoCallbackModel callback)
    {
        if (!momo.ValidateCallback(callback) || !await PaymentStoreAvailableAsync()) return false;
        var payment = await context.tblMomoPayment.AsNoTracking().SingleOrDefaultAsync(p => p.MomoOrderId == callback.OrderId);
        return payment != null && Matches(payment, callback) &&
            await AcceptVerifiedResultAsync(payment, callback.ResultCode!.Value, callback.TransId);
    }

    // No public action accepts a query response. Only this server-side request can supply it.
    public async Task<bool> ReconcileAsync(long paymentId)
    {
        if (!await PaymentStoreAvailableAsync()) return false;
        var payment = await context.tblMomoPayment.AsNoTracking().SingleOrDefaultAsync(p => p.Id == paymentId);
        if (payment == null) return false;
        if (payment.State == MomoPaymentState.Failed) return !payment.TransId.HasValue;
        if (payment.State == MomoPaymentState.Succeeded)
            return await IsVerifiedPaidAsync(payment.IdOrder);
        if (payment.State is MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview)
            return await TryApplyReceivedAsync(payment.Id, payment.IdOrder);
        if (payment.State != MomoPaymentState.Pending || payment.TransId.HasValue) return false;
        // Network I/O is outside database transactions/locks.
        var result = await momo.QueryPaymentAsync(payment.MomoOrderId);
        if (result == null || result.PartnerCode != payment.PartnerCode || result.OrderId != payment.MomoOrderId ||
            result.Amount != payment.Amount || result.ExtraData != payment.ExtraData || result.ResultCode == null) return false;
        return await AcceptVerifiedResultAsync(payment, result.ResultCode.Value, result.TransId);
    }

    internal async Task<bool> IsVerifiedPaidAsync(int orderId)
    {
        var order = await context.tblOrder.AsNoTracking().Include(o => o.Booking).Include(o => o.tblOrder_detail)
            .SingleOrDefaultAsync(o => o.IdOrder == orderId);
        if (order?.Booking == null) return false;
        var evidence = (await BookingFinancialEvidence.ReadAsync(context, this, order.Booking, [order]))[order.IdOrder];
        return BookingOrderGuards.GetOrderReadiness(evidence) == OrderReadiness.Paid;
    }

    public async Task RecordCreationResultAsync(long paymentId, MomoPaymentResult result)
    {
        var snapshot = await context.tblMomoPayment.AsNoTracking().SingleAsync(p => p.Id == paymentId);
        await using var transaction = await PaymentTransaction.BeginAsync(context);
        await PaymentTransaction.LockOrderAsync(context, snapshot.IdOrder);
        var payment = await context.tblMomoPayment.SingleAsync(p => p.Id == paymentId);
        await context.Entry(payment).ReloadAsync();
        if (payment.State != MomoPaymentState.Pending) return; // IPN can win the race with create response.
        if (result.Success) payment.PayUrl = result.PayUrl;
        else if (result.CanReleasePending && MomoResultCodes.IsFinalFailure(result.ResultCode))
        {
            payment.State = MomoPaymentState.Failed;
            payment.ResultCode = result.ResultCode;
            payment.CompletedAt = DateTime.UtcNow;
            await context.SaveChangesAsync();
            await new PromotionUsageService(context, this).ReleaseAsync(payment.IdOrder);
        }
        await context.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private async Task<bool> AcceptVerifiedResultAsync(tblMomoPayment snapshot, int code, long? transId)
    {
        await using (var transaction = await PaymentTransaction.BeginAsync(context))
        {
            await PaymentTransaction.LockOrderAsync(context, snapshot.IdOrder);
            var payment = await context.tblMomoPayment.SingleAsync(p => p.Id == snapshot.Id);
            await context.Entry(payment).ReloadAsync();
            if (payment.Amount != snapshot.Amount || payment.RequestId != snapshot.RequestId ||
                payment.MomoOrderId != snapshot.MomoOrderId || payment.PartnerCode != snapshot.PartnerCode) return false;
            if (payment.State == MomoPaymentState.Succeeded)
                return MomoResultCodes.IsSuccess(code) && payment.TransId == transId;
            if (payment.State == MomoPaymentState.Failed) return !payment.TransId.HasValue && payment.ResultCode == code;
            if (payment.State is not (MomoPaymentState.Pending or MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview) ||
                (payment.State == MomoPaymentState.Pending && payment.TransId.HasValue)) return false;
            if (payment.State is MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview)
            {
                if (!MomoResultCodes.IsSuccess(code)) return true; // Delayed pending event cannot rewind captured funds.
                if (payment.TransId != transId) return false;
            }
            else if (!MomoResultCodes.IsSuccess(code))
            {
                payment.ResultCode = code;
                if (MomoResultCodes.IsFinalFailure(code))
                {
                    payment.State = MomoPaymentState.Failed;
                    payment.CompletedAt = DateTime.UtcNow;
                    await context.SaveChangesAsync();
                    await new PromotionUsageService(context, this).ReleaseAsync(payment.IdOrder);
                }
                await context.SaveChangesAsync();
                await transaction.CommitAsync();
                return true;
            }
            else
            {
                if (transId is null or <= 0 || await context.tblMomoPayment.AnyAsync(p =>
                    p.PartnerCode == payment.PartnerCode && p.TransId == transId && p.Id != payment.Id)) return false;
                payment.State = MomoPaymentState.PaymentReceived;
                payment.TransId = transId;
                payment.ResultCode = code;
                payment.CompletedAt = DateTime.UtcNow;
                await context.SaveChangesAsync();
            }
            // Durable receipt is committed BEFORE applying points or order mutations.
            await transaction.CommitAsync();
        }
        return await TryApplyReceivedAsync(snapshot.Id, snapshot.IdOrder);
    }

    private async Task<bool> TryApplyReceivedAsync(long paymentId, int orderId)
    {
        try { return await ApplyReceivedCoreAsync(paymentId, orderId); }
        catch (PaymentNeedsReviewException)
        {
            // The failed settlement transaction has been disposed/rolled back; the receipt remains.
            context.ChangeTracker.Clear();
            await using var transaction = await PaymentTransaction.BeginAsync(context);
            var closedBookingId = await context.tblOrder.AsNoTracking().Where(o=>o.IdOrder==orderId).Select(o=>o.IdBooking).SingleAsync();
            if(closedBookingId.HasValue)await PaymentTransaction.LockBookingAsync(context,closedBookingId.Value);
            await PaymentTransaction.LockOrderAsync(context, orderId);
            var payment = await context.tblMomoPayment.SingleAsync(p => p.Id == paymentId);
            if (payment.State == MomoPaymentState.PaymentReceived) payment.State = MomoPaymentState.NeedsReview;
            var closedOrder = await context.tblOrder.Include(o=>o.Booking).Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdOrder==orderId);
            if (BookingWorkflowJournal.ReceiptMatches(payment,closedOrder))
                await new BookingWorkflowJournal(context).LateReceiptAsync(closedOrder,payment);
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
            return true; // ACK receipt; reconciliation can reapply after the business issue is resolved.
        }
    }

    private async Task<bool> ApplyReceivedCoreAsync(long paymentId, int orderId)
    {
        await using var transaction = await PaymentTransaction.BeginAsync(context);
        var bookingId = await context.tblOrder.AsNoTracking().Where(o=>o.IdOrder==orderId).Select(o=>o.IdBooking).SingleAsync();
        if(bookingId.HasValue)await PaymentTransaction.LockBookingAsync(context,bookingId.Value);
        await PaymentTransaction.LockOrderAsync(context, orderId);
        var payment = await context.tblMomoPayment.SingleAsync(p => p.Id == paymentId);
        await context.Entry(payment).ReloadAsync();
        if (payment.State == MomoPaymentState.Succeeded) return true;
        if (payment.State is not (MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview)) return false;
        var order = await context.tblOrder.Include(o => o.Booking).ThenInclude(b => b.Customer)
            .Include(o => o.tblOrder_detail).SingleAsync(o => o.IdOrder == orderId);
        await context.Entry(order).ReloadAsync();
        try
        {
            if (order.Promotion != null && !order.Promotion.ConfirmedAtUtc.HasValue)
                throw new KD_Restaurant.Utilities.OrderValueException("Khuyến mãi chưa được chốt trước yêu cầu thanh toán.");
            KD_Restaurant.Utilities.OrderMoney.AssertInvariant(order,
                await context.tblOrder_detail.AsNoTracking().Where(d => d.IdOrder == order.IdOrder).ToListAsync(), membership.RedeemUnitVnd);
        }
        catch (KD_Restaurant.Utilities.OrderValueException ex)
        {
            logger?.LogWarning("Biên nhận {PaymentId}, đơn {OrderId} cần đối soát tiền: {Reason}", paymentId, orderId, ex.Message);
            throw new PaymentNeedsReviewException();
        }
        if (payment.IdOrder != orderId || payment.TransId is not > 0 || !payment.CompletedAt.HasValue ||
            !MomoResultCodes.IsSuccess(payment.ResultCode) || order.PaymentTime.HasValue || IsClosed(order) ||
            order.Booking.PrePayment.GetValueOrDefault() != 0 || order.TotalAmount != payment.OrderTotal ||
            order.PointsRedeemed.GetValueOrDefault() != payment.RedeemPoints ||
            order.RedeemAmount.GetValueOrDefault() != payment.RedeemAmount ||
            !KD_Restaurant.Utilities.PromotionMoney.MatchesPayment(payment, order))
            throw new PaymentNeedsReviewException();
        if (order.Booking.IdCustomer is int customerId)
            await PaymentTransaction.LockCardAsync(context, customerId);
        var evidence = (await BookingFinancialEvidence.ReadAsync(context, this, order.Booking, [order]))[orderId];
        if (!evidence.HasItems || BookingOrderGuards.GetOrderReadiness(evidence) is not
            (OrderReadiness.PaymentReceived or OrderReadiness.NeedsReview))
            throw new PaymentNeedsReviewException();
        await MarkOrderPaidAsync(order, payment.PaymentMethod, payment.CompletedAt?.ToLocalTime());
        payment.State = MomoPaymentState.Succeeded;
        await context.SaveChangesAsync();
        await transaction.CommitAsync();
        return true;
    }

    public async Task MarkOrderPaidAsync(tblOrder order, string method, DateTime? paidAt = null)
    {
        if(order.OrderType==OrderType.Delivery)
        {
            if(context.Database.CurrentTransaction==null||context.LedgerSettlementOrderId!=order.IdOrder||method!="Ledger / VNPAY"||
                order.Delivery?.PaymentChoice!=DeliveryPaymentChoice.Vnpay||order.HasVoidMarker||order.TimeOut.HasValue||
                order.Delivery.State is DeliveryState.Cancelled or DeliveryState.Failed||OrderBusinessContext.Branch(order)?.IsActive!=true)
                throw new PaymentNeedsReviewException();
            if(order.PaymentTime.HasValue)return;
            OrderMoney.AssertInvariant(order,order.tblOrder_detail,membership.RedeemUnitVnd);
            var rows=await context.OrderPayments.AsNoTracking().Where(p=>p.IdOrder==order.IdOrder).ToListAsync();
            if(!PaymentLedgerSummary.Calculate(order,rows,providerEvidence:await VnpayStore.EvidenceAsync(context,rows)).FullyCollected)throw new PaymentNeedsReviewException();
            var deliveryCustomer=await context.tblCustomer.SingleAsync(c=>c.IdCustomer==order.IdCustomer&&c.IsActive);
            await PaymentTransaction.LockCardAsync(context,deliveryCustomer.IdCustomer);
            PromotionMoney.ConfirmForPayment(order,DateTime.UtcNow,true);
            await new PromotionUsageService(context,this).RedeemAsync(order);
            if(order.PointsRedeemed.GetValueOrDefault()>0)
            {
                var deliveryRedemption=await membership.RedeemPointsAsync(deliveryCustomer,order.PointsRedeemed!.Value,order.IdOrder);
                if(deliveryRedemption.error!=null||deliveryRedemption.redeemedPoints!=order.PointsRedeemed||deliveryRedemption.redeemAmount!=order.RedeemAmount)throw new PaymentNeedsReviewException();
            }
            order.PaymentMethod=method;order.PaymentTime=paidAt??BookingSchedule.VietnamNow;
            order.PointsEarned=await membership.AwardPointsAsync(deliveryCustomer,order.IdOrder,DeliveryMoney.EarnBase(order));
            await context.SaveChangesAsync();return;
        }
        if (context.Database.CurrentTransaction == null) throw new InvalidOperationException("Payment settlement requires a transaction.");
        if(await PaymentLedgerStore.IsLedgerAsync(context,order.IdOrder)&&context.LedgerSettlementOrderId!=order.IdOrder)
            throw new PaymentNeedsReviewException();
        if (order.PaymentTime.HasValue) return;
        if (IsClosed(order)) throw new PaymentNeedsReviewException();
        try { KD_Restaurant.Utilities.PromotionMoney.ConfirmForPayment(order, DateTime.UtcNow,
                acceptFrozenQuote: method != BookingFinancialEvidence.Cash);
            KD_Restaurant.Utilities.OrderMoney.AssertInvariant(order,
            await context.tblOrder_detail.AsNoTracking().Where(d => d.IdOrder == order.IdOrder).ToListAsync(), membership.RedeemUnitVnd); }
        catch (KD_Restaurant.Utilities.OrderValueException ex)
        {
            logger?.LogWarning("Từ chối ghi nhận thanh toán đơn {OrderId}: {Reason}", order.IdOrder, ex.Message);
            throw new PaymentNeedsReviewException();
        }
        try{await BookingCheckoutLifecycle.ValidateAsync(context,order.Booking,order,membership.RedeemUnitVnd);}
        catch(OrderValueException){throw new PaymentNeedsReviewException();}
        var customer = order.Booking.Customer;
        try { await new PromotionUsageService(context, this).RedeemAsync(order); }
        catch (Exception ex) when (ex is KD_Restaurant.Utilities.OrderValueException or PromotionSchemaUnavailableException)
        { throw new PaymentNeedsReviewException(); }
        if (order.PointsRedeemed.GetValueOrDefault() > 0)
        {
            if (customer == null) throw new PaymentNeedsReviewException();
            var redeemed = await membership.RedeemPointsAsync(customer, order.PointsRedeemed!.Value, order.IdOrder);
            if (redeemed.error != null || redeemed.redeemedPoints != order.PointsRedeemed || redeemed.redeemAmount != order.RedeemAmount)
                throw new PaymentNeedsReviewException();
        }
        order.Booking.CheckoutCompleted=true;
        order.PaymentMethod = method;
        order.PaymentTime = paidAt ?? DateTime.Now;
        order.Status = 1;
        if (customer != null)
        {
            var earned = await membership.AwardPointsAsync(customer, order.IdOrder, order.PayableAmount);
            if (earned > 0) order.PointsEarned = earned;
        }
        await context.SaveChangesAsync();
    }
}

internal sealed class PaymentNeedsReviewException : InvalidOperationException
{
    public PaymentNeedsReviewException() : base("Giao dịch đã nhận tiền nhưng cần đối soát nghiệp vụ trước khi hoàn tất.") { }
}
