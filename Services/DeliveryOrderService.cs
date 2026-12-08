using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
namespace KD_Restaurant.Services;

public sealed record DeliveryQuote(int Goods,int Promotion,int Redeem,int Fee,int FlatFee,int Payable,int AvailablePoints);

// Delivery uses existing receipts, card and quota writers. No Booking/table or external provider call.
public sealed class DeliveryOrderService(KDContext db,AccessControl access,IMembershipService membership,
    MomoSettlementService settlement,IOptions<PaymentLedgerOptions> ledgerOptions,TimeProvider clock,IOptions<VnpayOptions>? vnpayOptions=null)
{
    private DateTime Now=>clock.GetUtcNow().UtcDateTime;
    private async Task<(tblUser User,tblCustomer Customer)> Owner(ClaimsPrincipal caller)
    {
        var user=await access.CurrentAsync(caller)??throw new UnauthorizedAccessException();
        if(user.Role?.RoleName!=RoleNames.Customer)throw new UnauthorizedAccessException();
        var customer=await db.tblCustomer.SingleOrDefaultAsync(c=>c.IdUser==user.IdUser&&c.IsActive)
            ??throw new OrderValueException("Vui lòng hoàn thiện hồ sơ khách hàng trước khi đặt giao hàng.");
        return(user,customer);
    }
    private async Task RequireLedger()
    {
        if(!ledgerOptions.Value.Enabled||!await PaymentLedgerStore.AvailableAsync(db))
            throw new OrderValueException("Giao hàng COD cần Payment Ledger sẵn sàng.");
    }
    private async Task<tblOrder> Build(ClaimsPrincipal caller,DeliveryCheckoutForm f,IReadOnlyList<CartItem> cart)
    {
        Validator.ValidateObject(f,new ValidationContext(f),true);
        if(!Enum.IsDefined(f.PaymentChoice))throw new OrderValueException("Chọn COD hoặc VNPAY.");
        if(f.PaymentChoice==DeliveryPaymentChoice.Vnpay&&(vnpayOptions?.Value.Enabled!=true||vnpayOptions.Value.Environment!="Sandbox"))
            throw new OrderValueException("VNPAY Sandbox chưa sẵn sàng. Chọn COD hoặc liên hệ nhà hàng.");
        await RequireLedger();
        var (_,customer)=await Owner(caller);
        var policy=await db.BranchDeliverySettings.Include(s=>s.Branch).SingleOrDefaultAsync(s=>s.IdBranch==f.BranchId&&s.IsEnabled&&s.Branch.IsActive)
            ??throw new OrderValueException("Chi nhánh chưa nhận giao hàng.");
        var scheduled=DeliveryPolicy.Schedule(f.Mode,f.ScheduledLocal,await db.tblRestaurantInfo.AsNoTracking().OrderBy(x=>x.Id).FirstOrDefaultAsync(),Now);
        if(cart.Count==0||cart.Count>200||cart.Select(c=>c.ProductKey).Distinct().Count()!=cart.Count)throw new OrderValueException("Giỏ hàng trống hoặc có dòng trùng.");
        var catalog=new ComboCatalog(db);
        await catalog.RequireCartScopeAsync(cart,OrderType.Delivery);
        var order=new tblOrder{OrderType=OrderType.Delivery,Customer=customer,IdCustomer=customer.IdCustomer,OrderDate=BookingSchedule.VietnamTime(Now),
            Status=1,RedeemAmount=0,PointsRedeemed=0,PointsEarned=0,IsPristineDraft=false,PaymentMethod=f.PaymentChoice==DeliveryPaymentChoice.Cod?"COD chưa thu":"VNPAY chưa thu",Notes=f.Note?.Trim()};
        foreach(var c in cart)
        {
            if(c.Quantity<=0||c.Quantity>1000||c.IdCombo.HasValue&&c.IdMenuItem!=0)throw new OrderValueException("Số lượng hoặc loại sản phẩm không hợp lệ.");
            var p=await catalog.ProductAsync(c.ProductKey,f.BranchId,OrderType.Delivery)??throw new OrderValueException("Món/Combo không còn khả dụng tại chi nhánh.");
            var line=ComboCatalog.Line(p,c.Quantity);line.Order=order;order.tblOrder_detail.Add(line);
        }
        var totals=OrderMoney.Totals(order.tblOrder_detail);order.TotalAmount=totals.Sale;order.OriginalAmount=totals.Original;
        order.Delivery=new(){Order=order,Branch=policy.Branch,IdBranch=f.BranchId,RecipientName=f.RecipientName.Trim(),Phone=f.Phone.Trim(),Address=f.Address.Trim(),
            Note=f.Note?.Trim(),Mode=f.Mode,ScheduledForUtc=scheduled,PaymentChoice=f.PaymentChoice,CreatedAtUtc=Now,
            FlatFeeSnapshot=policy.FlatFee,FreeShippingThresholdSnapshot=policy.FreeShippingThreshold};
        if(!string.IsNullOrWhiteSpace(f.PromotionCode))await OrderPromotionService.StageSnapshotAsync(db,order,f.PromotionCode);
        var d=order.Delivery;d.FeeBasisSnapshot=order.AmountAfterPromotion;
        order.DeliveryFeeAmount=DeliveryMoney.Fee(policy.FlatFee,policy.FreeShippingThreshold,d.FeeBasisSnapshot);
        if(f.Points>0)
        {
            var card=await db.tblMembershipCard.AsNoTracking().SingleOrDefaultAsync(c=>c.IdCustomer==customer.IdCustomer&&c.Status=="Active")
                ??throw new OrderValueException("Thẻ thành viên chưa hoạt động.");
            var held=await HeldPointsAsync(db,customer.IdCustomer);
            if(f.Points>Math.Max(0,card.Points-held)||membership.ConvertPointsToAmount(f.Points)>order.AmountAfterPromotion)
                throw new OrderValueException("Điểm vượt số dư khả dụng hoặc tiền món sau khuyến mãi.");
            order.PointsRedeemed=f.Points;order.RedeemAmount=membership.ConvertPointsToAmount(f.Points);
        }
        OrderMoney.AssertInvariant(order,order.tblOrder_detail,membership.RedeemUnitVnd);
        if(f.PaymentChoice==DeliveryPaymentChoice.Vnpay&&order.PayableAmount<=0)throw new OrderValueException("VNPAY cần số tiền lớn hơn 0. Vui lòng chọn COD cho đơn không còn nghĩa vụ tiền.");
        return order;
    }
    public static Task<int> HeldPointsAsync(KDContext db,int customerId,int excluding=0)=>db.tblOrder.Where(o=>o.IdOrder!=excluding&&o.OrderType==OrderType.Delivery&&o.IdCustomer==customerId&&
        o.PaymentTime==null&&!o.VoidedAtUtc.HasValue&&o.Delivery!=null&&o.Delivery.State!=DeliveryState.Cancelled&&o.Delivery.State!=DeliveryState.Failed)
        .SumAsync(o=>o.PointsRedeemed??0);
    public async Task<DeliveryQuote> QuoteAsync(ClaimsPrincipal caller,DeliveryCheckoutForm f,IReadOnlyList<CartItem> cart)
    {
        // Reuse snapshot eligibility without persisting preview entities.
        await using var tx=await PaymentTransaction.BeginAsync(db);
        var o=await Build(caller,f,cart);
        var card=await db.tblMembershipCard.AsNoTracking().SingleOrDefaultAsync(c=>c.IdCustomer==o.IdCustomer&&c.Status=="Active");
        var available=Math.Max(0,(card?.Points??0)-await HeldPointsAsync(db,o.IdCustomer!.Value));
        var quote=new DeliveryQuote(o.TotalAmount!.Value,o.PromotionDiscountAmount,o.RedeemAmount??0,o.DeliveryFeeAmount,o.Delivery!.FlatFeeSnapshot,o.PayableAmount,available);
        await tx.RollbackAsync();db.ChangeTracker.Clear();return quote;
    }
    // Read-only preparation before personal/contact fields are entered at checkout.
    // Same price/promotion/shipping pipeline; never invent recipient data for validation.
    public async Task<DeliveryQuote> QuotePreparationAsync(ClaimsPrincipal caller,int branch,IReadOnlyList<CartItem> cart,string? code,DateTime? scheduled)
    {
        await RequireLedger();var (_,customer)=await Owner(caller);
        await using var tx=db.Database.CurrentTransaction==null?await PaymentTransaction.BeginAsync(db):null;
        try
        {
            var policy=await db.BranchDeliverySettings.AsNoTracking().SingleOrDefaultAsync(s=>s.IdBranch==branch&&s.IsEnabled&&s.Branch.IsActive)
                ??throw new OrderValueException("Chi nhánh chưa nhận giao hàng.");
            DeliveryPolicy.Schedule(scheduled.HasValue?DeliveryMode.Scheduled:DeliveryMode.Immediate,scheduled,await db.tblRestaurantInfo.AsNoTracking().OrderBy(i=>i.Id).FirstOrDefaultAsync(),Now);
            if(cart.Count==0||cart.Count>200||cart.Select(c=>c.ProductKey).Distinct().Count()!=cart.Count)throw new OrderValueException("Giỏ hàng trống hoặc có dòng trùng.");
            var catalog=new ComboCatalog(db);await catalog.RequireCartScopeAsync(cart,OrderType.Delivery);
            var lines=new List<tblOrder_detail>();
            foreach(var c in cart)
            {
                if(c.Quantity is <1 or >1000)throw new OrderValueException("Số lượng không hợp lệ.");
                var product=await catalog.ProductAsync(c.ProductKey,branch,OrderType.Delivery)??throw new OrderValueException("Món/Combo không còn khả dụng.");
                lines.Add(ComboCatalog.Line(product,c.Quantity));
            }
            var goods=OrderMoney.Totals(lines).Sale;var discount=0;
            if(!string.IsNullOrWhiteSpace(code))
            {
                var quote=await new PromotionCatalogService(db,settlement).QuoteAsync(branch,goods,code,OrderMoney.Sum(lines.Where(l=>l.IdCombo.HasValue).Select(l=>l.Amount)),OrderType.Delivery);
                var promotion=await db.tblPromotion.Where(p=>p.Code==quote.Code).Select(p=>p.IdPromotion).SingleAsync();
                await new PromotionUsageService(db,settlement).CheckAvailableAsync(promotion,customer.IdCustomer);discount=quote.DiscountAmount;
            }
            var fee=DeliveryMoney.Quote(policy,goods,discount);
            return new(goods,discount,0,fee,policy.FlatFee,OrderMoney.Payable(goods,0,discount,fee),0);
        }
        finally
        {
            if(tx!=null)await tx.RollbackAsync();
        }
    }
    private static string Fingerprint(DeliveryCheckoutForm f,IReadOnlyList<CartItem> cart)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{
        f.BranchId,Name=f.RecipientName.Trim(),Phone=f.Phone.Trim(),Address=f.Address.Trim(),Note=f.Note?.Trim(),f.Mode,f.ScheduledLocal,
        Code=f.PromotionCode?.Trim().ToUpperInvariant(),f.Points,f.PaymentChoice,Lines=cart.OrderBy(c=>c.ProductKey).Select(c=>new{c.ProductKey,c.Quantity})}))));
    public async Task<int> CreateAsync(ClaimsPrincipal caller,DeliveryCheckoutForm f,IReadOnlyList<CartItem> cart,DeliveryQuote? expected=null)
    {
        if(f.RequestKey==Guid.Empty)throw new OrderValueException("Thiếu mã yêu cầu. Vui lòng mở lại giỏ hàng.");
        var (_,customer)=await Owner(caller);var hash=(f.PaymentChoice==DeliveryPaymentChoice.Cod?"COD_REQUEST:":"VNPAY_REQUEST:")+Fingerprint(f,cart);
        await using var tx=await PaymentTransaction.BeginAsync(db);
        var resource="DeliveryCreate:"+f.RequestKey.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={resource},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; IF @r<0 THROW 51000,'Delivery request lock unavailable',1;");
        var prior=await db.OrderDeliveryEvents.Include(e=>e.Delivery).ThenInclude(d=>d.Order).SingleOrDefaultAsync(e=>e.RequestKey==f.RequestKey);
        if(prior!=null)
        {
            if(prior.Delivery.Order.IdCustomer!=customer.IdCustomer||prior.Reason!=hash)throw new OrderValueException("Mã yêu cầu đã dùng cho nội dung khác.");
            await tx.CommitAsync();return prior.IdOrder;
        }
        await PaymentTransaction.LockCardAsync(db,customer.IdCustomer);
        var order=await Build(caller,f,cart);
        if(expected!=null&&(expected.Goods!=order.TotalAmount||expected.Promotion!=order.PromotionDiscountAmount||expected.Redeem!=order.RedeemAmount||expected.Fee!=order.DeliveryFeeAmount||expected.Payable!=order.PayableAmount))
            throw new OrderValueException("Giá hoặc chính sách đã thay đổi. Vui lòng kiểm tra lại tổng tiền trước khi đặt.");
        db.tblOrder.Add(order);
        var actor=(await access.CurrentAsync(caller))!.IdUser;
        db.OrderDeliveryEvents.Add(new(){Delivery=order.Delivery!,RequestKey=f.RequestKey,ToState=DeliveryState.AwaitingAcceptance,ActorUserId=actor,OccurredAtUtc=Now,Reason=hash});
        await db.SaveChangesAsync();
        if(order.Promotion!=null)
        {
            await new PromotionUsageService(db,settlement).ReserveAsync(order);
            PromotionMoney.ConfirmForPayment(order,Now);
        }
        await db.SaveChangesAsync();await tx.CommitAsync();return order.IdOrder;
    }
    public async Task<tblOrder> ReadAsync(ClaimsPrincipal caller,int id,bool employee=false,string? permission=null)
    {
        var identity=await OrderBusinessContext.RequireAccessAsync(db,access,caller,id,employee?permission??PermissionKeys.BookingManagement:null);
        if(identity.Type!=OrderType.Delivery)throw new UnauthorizedAccessException();
        return await db.tblOrder.Include(o=>o.Customer).Include(o=>o.Delivery).ThenInclude(d=>d!.Branch)
            .Include(o=>o.tblOrder_detail).ThenInclude(d=>d.MenuItem).Include(o=>o.tblOrder_detail).ThenInclude(d=>d.ComboComponents)
            .SingleAsync(o=>o.IdOrder==id&&o.OrderType==OrderType.Delivery);
    }
    private async Task NoExternalAsync(int id)
    {
        if(await db.tblMomoPayment.AnyAsync(p=>p.IdOrder==id)||
            await VnpayStore.AvailableAsync(db)&&await db.VnpayPayments.AnyAsync(v=>v.IdOrder==id)||
            await TenderStore.HasObligationAsync(db,id))throw new OrderValueException("Có giao dịch khác cần xử lý; không thể thao tác COD.");
    }
    public async Task TransitionAsync(ClaimsPrincipal caller,int id,DeliveryState to,Guid key,string version,string? reason,bool employee)
    {
        if(key==Guid.Empty||!Enum.IsDefined(to)||reason?.Trim().Length>500)throw new OrderValueException("Yêu cầu không hợp lệ hoặc ghi chú vượt 500 ký tự.");
        await using var tx=await PaymentTransaction.BeginAsync(db);await PaymentTransaction.LockOrderAsync(db,id);
        var permission=to is DeliveryState.Cancelled or DeliveryState.Failed?"cancel":"confirm";
        var order=await ReadAsync(caller,id,employee,PermissionKeys.BookingManagement+"."+permission);var d=order.Delivery!;
        var old=await db.OrderDeliveryEvents.SingleOrDefaultAsync(e=>e.RequestKey==key);
        if(old!=null)
        {
            if(old.IdOrder!=id||old.ToState!=to||old.ActorUserId!=(await access.CurrentAsync(caller))!.IdUser||old.Reason!=reason?.Trim())throw new OrderValueException("Yêu cầu lặp không khớp.");
            await tx.CommitAsync();return;
        }
        if(!employee&&(to!=DeliveryState.Cancelled||d.State!=DeliveryState.AwaitingAcceptance))throw new OrderValueException("Khách chỉ tự hủy trước khi nhà hàng tiếp nhận.");
        if(!DeliveryPolicy.Next(d.State).Contains(to)||order.HasVoidMarker||order.TimeOut.HasValue)
            throw new OrderValueException("Không thể chuyển trạng thái này. Vui lòng tải lại đơn.");
        if(d.PaymentChoice==DeliveryPaymentChoice.Vnpay&&to is not(DeliveryState.Cancelled or DeliveryState.Failed)&&!order.PaymentTime.HasValue)
            throw new OrderValueException("Đơn VNPAY phải được xác minh thanh toán trước khi tiếp nhận/giao.");
        CheckVersion(d.RowVersion,version);
        if(to is DeliveryState.Cancelled or DeliveryState.Failed)
        {
            if(string.IsNullOrWhiteSpace(reason)||reason.Trim().Length>500)throw new OrderValueException("Nhập lý do hủy/giao thất bại (tối đa 500 ký tự).");
            if(d.PaymentChoice==DeliveryPaymentChoice.Cod)await NoExternalAsync(id);
            var fullyRefunded=false;
            if(employee&&order.PaymentTime.HasValue&&d.PaymentChoice==DeliveryPaymentChoice.Vnpay)
            {
                var rows=await db.OrderPayments.AsNoTracking().Where(p=>p.IdOrder==id).ToListAsync();
                var refundRows=await db.VnpayRefunds.AsNoTracking().Where(r=>r.IdOrder==id).ToListAsync();
                var successful=refundRows.Where(r=>r.State==VnpayRefundState.Succeeded).ToList();
                var rids=successful.Select(r=>r.Id).ToArray();
                var verifiedAudits=await db.VnpayRefundAudits.AsNoTracking().Where(a=>rids.Contains(a.RefundId)&&a.Outcome=="SUCCEEDED").ToListAsync();
                fullyRefunded=PaymentLedgerSummary.Calculate(order,rows,providerEvidence:await VnpayStore.EvidenceAsync(db,rows)).FullyCollected&&
                    successful.Sum(r=>(long)r.Amount)==order.PayableAmount&&successful.All(r=>verifiedAudits.Count(a=>a.RefundId==r.Id&&a.AmountDelta==-r.Amount)==1)&&
                    refundRows.All(r=>r.State is VnpayRefundState.Succeeded or VnpayRefundState.Failed)&&!await db.tblPointHistory.AnyAsync(h=>h.ReferenceId==id);
            }
            if(!fullyRefunded&&(await db.VnpayPayments.AnyAsync(v=>v.IdOrder==id&&(v.State!=VnpayState.Failed&&v.State!=VnpayState.Expired||v.ReviewReason!=null))||
                order.PaymentTime.HasValue||await db.OrderPayments.AnyAsync(p=>p.IdOrder==id&&p.Status!=LedgerStatus.Failed)||await db.tblPointHistory.AnyAsync(h=>h.ReferenceId==id)))
                throw new OrderValueException("Đơn đã có chứng từ/điểm; cần xử lý tài chính trước khi hủy, không tự hoàn tiền.");
        }
        db.OrderDeliveryEvents.Add(new(){IdOrder=id,RequestKey=key,FromState=d.State,ToState=to,ActorUserId=(await access.CurrentAsync(caller))!.IdUser,OccurredAtUtc=Now,Reason=reason?.Trim()});
        d.State=to;d.UpdatedAtUtc=Now;
        if((to is DeliveryState.Cancelled or DeliveryState.Failed) && !order.PaymentTime.HasValue)
        {
            order.Status=0;order.VoidedAtUtc=Now;order.VoidedByUserId=(await access.CurrentAsync(caller))!.IdUser;order.VoidReason=reason!.Trim();
            // The locked guards above prove every receipt is a final failure.
            // Authorize this narrowly scoped delivery cancellation, not legacy writers.
            db.LedgerSettlementOrderId=id;
            try{await new PromotionUsageService(db,settlement).ReleaseAsync(id);}
            catch{db.LedgerSettlementOrderId=null;throw;}
        }
        // Delivery completion and receipt settlement are independent.
        if(to==DeliveryState.Delivered&&order.PaymentTime.HasValue)
        {db.LedgerSettlementOrderId=id;order.TimeOut=BookingSchedule.VietnamTime(Now);}
        try{await db.SaveChangesAsync();await tx.CommitAsync();}finally{db.LedgerSettlementOrderId=null;}
    }
    public async Task CollectAsync(ClaimsPrincipal caller,int id,Guid key,string version,bool received)
    {
        if(!received||key==Guid.Empty)throw new OrderValueException("Phải xác nhận đã thực nhận tiền COD.");
        await RequireLedger();await using var tx=await PaymentTransaction.BeginAsync(db);await PaymentTransaction.LockOrderAsync(db,id);
        var o=await ReadAsync(caller,id,true,PermissionKeys.BookingManagement+".settle");var d=o.Delivery!;var actor=(await access.CurrentAsync(caller))!.IdUser;
        var previous=await db.OrderPayments.SingleOrDefaultAsync(p=>p.RequestIdempotencyKey==key);
        if(previous!=null)
        {if(previous.IdOrder!=id||previous.ActorId!=actor||previous.PaymentMethod!=LedgerMethod.Cash||previous.Amount!=o.PayableAmount)throw new OrderValueException("Mã khoản thu không khớp.");await tx.CommitAsync();return;}
        if(o.PaymentTime.HasValue){if(o.PayableAmount==0){await tx.CommitAsync();return;}throw new OrderValueException("Đơn đã được thu tiền.");}
        CheckVersion(d.RowVersion,version);
        if(d.PaymentChoice!=DeliveryPaymentChoice.Cod||d.State is not(DeliveryState.OutForDelivery or DeliveryState.Delivered)||o.HasVoidMarker||o.TimeOut.HasValue)
            throw new OrderValueException("Chỉ ghi nhận COD khi đang giao hoặc đã giao.");
        await NoExternalAsync(id);
        if(await db.OrderPayments.AnyAsync(p=>p.IdOrder==id)||await db.tblPointHistory.AnyAsync(p=>p.ReferenceId==id)||o.PointsEarned.GetValueOrDefault()!=0||o.TotalCost.HasValue)
            throw new OrderValueException("Có chứng từ/điểm không khớp; dừng thu tiền để tránh trùng.");
        await PaymentTransaction.LockCardAsync(db,o.IdCustomer!.Value);
        OrderMoney.AssertInvariant(o,o.tblOrder_detail,membership.RedeemUnitVnd);PromotionMoney.ConfirmForPayment(o,Now,true);
        if(o.Promotion!=null)
        {
            var usage=await db.tblPromotionUsage.SingleOrDefaultAsync(u=>u.IdOrder==id&&u.IdPromotion==o.Promotion.IdPromotion);
            if(usage?.State!=PromotionUsageState.Reserved)throw new OrderValueException("Thiếu lượt khuyến mãi đang giữ, cần kiểm tra trước khi thu COD.");
        }
        if(o.PayableAmount>0)db.OrderPayments.Add(new(){IdOrder=id,RequestIdempotencyKey=key,ActorId=actor,Amount=o.PayableAmount,Status=LedgerStatus.Confirmed,
            PaymentMethod=LedgerMethod.Cash,PaymentProvider=LedgerProvider.None,CreatedAtUtc=Now,ConfirmedAtUtc=Now,Evidence="Nhân viên xác nhận thực thu COD",
            GoodsSnapshot=o.TotalAmount!.Value,DeliveryFeeSnapshot=o.DeliveryFeeAmount,PromotionSnapshot=o.PromotionDiscountAmount,
            RedeemSnapshot=o.RedeemAmount??0,PointsSnapshot=o.PointsRedeemed??0,PayableSnapshot=o.PayableAmount});
        await db.SaveChangesAsync();db.LedgerSettlementOrderId=id;
        try
        {
            if(o.PointsRedeemed>0)
            {
                var used=await membership.RedeemPointsAsync(o.Customer,o.PointsRedeemed.Value,id);
                if(used.error!=null||used.redeemedPoints!=o.PointsRedeemed||used.redeemAmount!=o.RedeemAmount)throw new OrderValueException(used.error??"Không thể dùng điểm đã giữ.");
            }
            await new PromotionUsageService(db,settlement).RedeemAsync(o);
            o.PaymentMethod="Ledger / COD";o.PaymentTime=BookingSchedule.VietnamTime(Now);
            o.PointsEarned=await membership.AwardPointsAsync(o.Customer,id,DeliveryMoney.EarnBase(o));
            if(d.State==DeliveryState.Delivered)o.TimeOut=BookingSchedule.VietnamTime(Now);
            d.UpdatedAtUtc=Now;
            await db.SaveChangesAsync();await tx.CommitAsync();
        }
        finally{db.LedgerSettlementOrderId=null;}
    }
    internal static void CheckVersion(byte[] actual,string value)
    {
        byte[] expected;try{expected=Convert.FromBase64String(value??"");}catch(FormatException){throw new OrderValueException("Phiên bản không hợp lệ. Tải lại đơn.");}
        if(!actual.SequenceEqual(expected))throw new OrderValueException("Đơn đã thay đổi. Vui lòng tải lại trước khi thao tác.");
    }
}
