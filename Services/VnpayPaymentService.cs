using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KD_Restaurant.Services;

public sealed record VnpayStartResult(Guid Id,string Url);
public sealed record VnpayIpnResult(string RspCode,string Message);
public sealed record VnpayQueryResult(int OrderId,string Code,string Message);
public sealed record CounterVnpayPage(VnpayPayment Payment,string? Url);
public sealed record VnpayReturnState(int OrderId,int BookingId,Guid PaymentId,bool Counter,bool Received,string State)
{
    public bool IsDelivery { get; init; }
    public string TxnRef { get; init; } = "";
    public string? TransactionNo { get; init; }
    public int RequestedAmount { get; init; }
    public int? ReceivedAmount { get; init; }
    public bool OrderAmountsVerified { get; init; }
    public int OrderPayable { get; init; }
    public long ConfirmedTotal { get; init; }
    public long HeldTotal { get; init; }
    public long Remaining { get; init; }
    public bool OrderFullyPaid { get; init; }
    public bool CanContinueBooking { get; init; }
    public bool CanRetry { get; init; }
}
public sealed record VnpayCustomerState(int OrderId,int BookingId,int Payable,bool CanStart,string Message,
    IReadOnlyList<VnpayPayment> Attempts){public bool IsDelivery {get;init;}}

public sealed class VnpayPaymentService(KDContext db,MomoSettlementService settlement,IVnpayGateway gateway,
    IOptions<VnpayOptions> options,IOptions<PaymentLedgerOptions> ledgerOptions,TimeProvider clock,
    IVnpayQueryDrClient? queryDr=null,VnpayQueryDrLimit? queryLimit=null,KD_Restaurant.Security.AccessControl? access=null,
    ILogger<VnpayPaymentService>? logger=null, IWebHostEnvironment? hostEnvironment=null)
{
    private enum EvidenceSource { Ipn, QueryDr, SandboxReturn }
    public bool SandboxDemoEnabled=>hostEnvironment?.IsDevelopment()==true&&options.Value.SandboxDemo&&
        options.Value.Environment=="Sandbox"&&options.Value.Enabled&&ledgerOptions.Value.Enabled;
    private static readonly VnpayQueryDrLimit DefaultQueryLimit=new();
    private DateTime Now=>clock.GetUtcNow().UtcDateTime;
    private async Task RequireAsync()
    {
        if(!ledgerOptions.Value.Enabled||!options.Value.Enabled||options.Value.Environment!="Sandbox")
            throw new InvalidOperationException("Thanh toán VNPAY chưa được bật.");
        if(db.Database.IsSqlServer()&&new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(db.Database.GetConnectionString()).MultipleActiveResultSets)
            throw new InvalidOperationException("VNPAY settlement yêu cầu SQL savepoint, không sử dụng MARS.");
        await VnpayStore.RequireAsync(db);
    }
    private async Task<int> CustomerAsync(ClaimsPrincipal caller)
    {
        if(caller.Identity?.IsAuthenticated!=true||caller.FindAll(ClaimTypes.Role).Count()!=1||caller.FindFirstValue(ClaimTypes.Role)!="Customer"||
            !int.TryParse(caller.FindFirstValue(ClaimTypes.NameIdentifier),out var id)||
            !await db.tblUser.AnyAsync(u=>u.IdUser==id&&u.IsActive&&u.Role!=null&&u.Role.RoleName=="Customer"))throw new UnauthorizedAccessException();
        return id;
    }
    private async Task<tblOrder> OwnedAsync(ClaimsPrincipal caller,int orderId,bool locked)
    {
        var userId=await CustomerAsync(caller);
        if(await db.tblOrder.AnyAsync(o=>o.IdOrder==orderId&&o.OrderType==OrderType.Delivery))
        {
            if(!await db.tblOrder.AnyAsync(o=>o.IdOrder==orderId&&o.Customer.IdUser==userId&&o.Customer.IsActive&&o.Delivery!=null&&o.Delivery.Branch.IsActive))throw new UnauthorizedAccessException();
            if(locked)await PaymentTransaction.LockOrderAsync(db,orderId);
            var deliveryOrder=await db.tblOrder.Include(o=>o.Customer).Include(o=>o.Delivery).ThenInclude(d=>d!.Branch).Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdOrder==orderId);
            if(locked){await db.Entry(deliveryOrder).ReloadAsync();await db.Entry(deliveryOrder.Delivery!).ReloadAsync();}
            if(deliveryOrder.Customer.IdUser!=userId||!deliveryOrder.Customer.IsActive)throw new UnauthorizedAccessException();
            OrderBusinessContext.Resolve(deliveryOrder);return deliveryOrder;
        }
        var bookingId=await db.tblOrder.Where(o=>o.IdOrder==orderId&&o.Customer!=null&&o.Customer.IdUser==userId&&o.Customer.IsActive&&
            o.Booking.IdCustomer==o.IdCustomer).Select(o=>o.IdBooking).SingleOrDefaultAsync();
        if(!bookingId.HasValue)throw new UnauthorizedAccessException();
        if(locked){await PaymentTransaction.LockBookingAsync(db,bookingId.Value);await PaymentTransaction.LockOrderAsync(db,orderId);}
        var order=await db.tblOrder.Include(o=>o.Booking).ThenInclude(b=>b.Customer).Include(o=>o.Booking).ThenInclude(b=>b.Branch)
            .Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdOrder==orderId);
        if(locked){await db.Entry(order).ReloadAsync();await db.Entry(order.Booking).ReloadAsync();}
        if(order.IdCustomer!=order.Booking.IdCustomer||order.Booking.Customer?.IdUser!=userId||!order.Booking.Customer.IsActive)throw new UnauthorizedAccessException();
        return order;
    }
    private async Task<int> AssertCanStartAsync(tblOrder order,bool counter=false)
    {
        if(order.OrderType==OrderType.Delivery)
        {
            if(counter||order.Delivery?.PaymentChoice!=DeliveryPaymentChoice.Vnpay||order.Delivery.State!=DeliveryState.AwaitingAcceptance)
                throw new OrderValueException("Đơn giao chỉ thanh toán VNPAY toàn bộ trước khi nhà hàng tiếp nhận.");
            await new ComboCatalog(db).RequireCartScopeAsync(order.tblOrder_detail.Where(d=>d.IdCombo.HasValue).Select(d=>new CartItem{IdCombo=d.IdCombo}),OrderType.Delivery);
            foreach(var line in order.tblOrder_detail)
            {
                var product=await new ComboCatalog(db).ProductAsync(line.IdCombo.HasValue?-line.IdCombo.Value:line.IdMenuItem??0,order.Delivery.IdBranch,OrderType.Delivery);
                if(product==null||OrderMoney.CatalogPrice(product.Price,product.PriceSale)!=line.PriceSale)
                    throw new OrderValueException("Món/Combo hoặc giá bán đã thay đổi. Liên hệ nhà hàng trước khi thanh toán; không tự sửa snapshot.");
            }
        }
        if(order.PaymentTime.HasValue||order.TotalCost.HasValue||!BusinessOpen(order)||order.tblOrder_detail.Count==0||order.PayableAmount<=0||
            order.PointsEarned.GetValueOrDefault()!=0)throw new OrderValueException("Order không đủ điều kiện thanh toán VNPAY.");
        if(!await settlement.PaymentStoreAvailableAsync()||await db.tblMomoPayment.AnyAsync(p=>p.IdOrder==order.IdOrder)||
            await db.tblPointHistory.AnyAsync(h=>h.ReferenceId==order.IdOrder)||
            (await TenderStore.AvailableAsync(db)&&await db.PaymentTenders.AnyAsync(p=>p.IdOrder==order.IdOrder)))
            throw new OrderValueException("Order có chứng từ MoMo/legacy/demo hoặc điểm; không thể chuyển sang VNPAY.");
        if(order.PaymentMethod is "Tiền mặt" or "Điểm thành viên" or "Ví MoMo" or "MoMo" or "Thẻ ATM nội địa (qua MoMo)")throw new OrderValueException("Header cũ cần xác minh trước khi thanh toán.");
        OrderMoney.AssertInvariant(order,order.tblOrder_detail,settlement.RedeemUnitVnd);
        if(order.PointsRedeemed.GetValueOrDefault()>0&&!await db.tblMembershipCard.AnyAsync(c=>c.IdCustomer==order.IdCustomer&&c.Status=="Active"&&c.Points>=order.PointsRedeemed))
            throw new OrderValueException("Điểm hiện có không đủ cho snapshot đổi điểm; chưa tạo yêu cầu thanh toán.");
        var rows=await db.OrderPayments.AsNoTracking().Where(p=>p.IdOrder==order.IdOrder).ToListAsync();
        if(rows.Count>0)
        {
            var summary=PaymentLedgerSummary.Calculate(order,rows,providerEvidence:await VnpayStore.EvidenceAsync(db,rows));
            // Customer pays the whole Order; staff may allocate a partial counter receipt.
            if(!summary.Verified||summary.Held!=0||summary.Available<=0||(!counter&&(summary.Confirmed!=0||summary.Available!=order.PayableAmount)))
                throw new OrderValueException("Order có khoản đã thu/đang giữ hoặc cần kiểm tra. Khách không tự chia nhỏ thanh toán.");
            if(order.Promotion!=null&&!rows.Any(p=>p.Status==LedgerStatus.Confirmed)&&!rows.All(p=>p.Status==LedgerStatus.Failed))
                throw new OrderValueException("Order có lịch sử ledger và snapshot khuyến mãi đã khóa. Liên hệ nhà hàng để kiểm tra trước khi tạo lần thanh toán mới.");
            return checked((int)summary.Available);
        }
        return order.PayableAmount;
    }
    public async Task<VnpayCustomerState> ReadAsync(ClaimsPrincipal caller,int orderId)
    {
        await RequireAsync();var order=await OwnedAsync(caller,orderId,false);
        var attempts=await db.VnpayPayments.AsNoTracking().Where(v=>v.IdOrder==orderId).OrderByDescending(v=>v.CreatedAtUtc).ToListAsync();
        try{await AssertCanStartAsync(order);return new(orderId,order.IdBooking??0,order.PayableAmount,true,"Thanh toán toàn bộ nghĩa vụ Order.",attempts){IsDelivery=order.OrderType==OrderType.Delivery};}
        catch(OrderValueException ex){return new(orderId,order.IdBooking??0,order.PayableAmount,false,ex.Message,attempts){IsDelivery=order.OrderType==OrderType.Delivery};}
    }
    public async Task<VnpayStartResult> StartAsync(ClaimsPrincipal caller,int orderId,Guid requestKey,string ipAddress)
        =>await StartCoreAsync(caller,orderId,requestKey,ipAddress,false);
    public async Task<VnpayStartResult> StartCounterAsync(ClaimsPrincipal caller,int orderId,Guid requestKey,string ipAddress,int? amount=null)
        =>await StartCoreAsync(caller,orderId,requestKey,ipAddress,true,amount);
    private async Task<tblOrder> CounterOrderAsync(ClaimsPrincipal caller,int orderId,bool locked)
    {
        if(await db.tblOrder.AnyAsync(o=>o.IdOrder==orderId&&o.OrderType==OrderType.Delivery))
        {
            if(locked||access==null||!await access.RouteAsync(caller,"VnpayTransactions","Details"))throw new UnauthorizedAccessException();
            await OrderBusinessContext.RequireAccessAsync(db,access,caller,orderId,PermissionKeys.BookingManagement);
            return await db.tblOrder.Include(o=>o.Customer).Include(o=>o.Delivery).ThenInclude(d=>d!.Branch).Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdOrder==orderId);
        }
        if(access==null||!await access.RouteAsync(caller,"PaymentLedger","Vnpay"))throw new UnauthorizedAccessException();
        var branches=await access.BranchesAsync(caller);
        var bid=await db.tblOrder.Where(o=>o.IdOrder==orderId&&branches.Any(b=>b.IdBranch==o.Booking.IdBranch)).Select(o=>o.IdBooking).SingleOrDefaultAsync()??throw new UnauthorizedAccessException();
        if(locked){await PaymentTransaction.LockBookingAsync(db,bid);await PaymentTransaction.LockOrderAsync(db,orderId);}
        var order=await db.tblOrder.Include(o=>o.Booking).ThenInclude(b=>b.Branch).Include(o=>o.Booking).ThenInclude(b=>b.Customer).Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdOrder==orderId);
        if(locked){await db.Entry(order).ReloadAsync();await db.Entry(order.Booking).ReloadAsync();}
        if(!await branches.AnyAsync(b=>b.IdBranch==order.Booking.IdBranch))throw new UnauthorizedAccessException();return order;
    }
    private async Task<VnpayStartResult> StartCoreAsync(ClaimsPrincipal caller,int orderId,Guid requestKey,string ipAddress,bool counter,int? allocatedAmount=null)
    {
        await RequireAsync();if(requestKey==Guid.Empty)throw new OrderValueException("Thiếu khóa yêu cầu.");
        if(counter&&allocatedAmount.HasValue&&allocatedAmount.Value<=0)throw new OrderValueException("Nhập số tiền VNPAY lớn hơn 0.");
        if(counter)await CounterOrderAsync(caller,orderId,false);else await OwnedAsync(caller,orderId,false);
        await using var tx=await PaymentTransaction.BeginAsync(db);var order=counter?await CounterOrderAsync(caller,orderId,true):await OwnedAsync(caller,orderId,true);
        var actor=counter?(await access!.CurrentAsync(caller))!.IdUser:await CustomerAsync(caller);
        var previous=await db.OrderPayments.SingleOrDefaultAsync(p=>p.RequestIdempotencyKey==requestKey);
        if(previous!=null)
        {
            var old=await db.VnpayPayments.SingleOrDefaultAsync(v=>v.OrderPaymentId==previous.Id);
            if(old==null||old.IdOrder!=orderId||old.CustomerUserId!=actor||(previous.Evidence?.StartsWith("COUNTER_VNPAY:",StringComparison.Ordinal)==true)!=counter||
                (counter&&allocatedAmount.HasValue&&previous.Amount!=allocatedAmount.Value)||old.State!=VnpayState.Pending||Now>=old.ExpiresAtUtc)
                throw new OrderValueException("Yêu cầu đã xử lý hoặc không còn sử dụng được. Kiểm tra trạng thái, không tạo lại giao dịch.");
            var reused=gateway.BuildUrl(new(old.TxnRef,old.Amount,old.OrderInfo,old.CreatedAtUtc,old.ExpiresAtUtc,ipAddress));
            await tx.CommitAsync();return new(old.Id,reused);
        }
        var available=await AssertCanStartAsync(order,counter);
        var amount=counter?allocatedAmount??available:available;
        if(amount<=0||amount>available)throw new OrderValueException("Số tiền VNPAY phải lớn hơn 0 và không vượt số tiền còn được thu.");
        // Point balance is not spent here. Verified settlement atomically rechecks/redeems;
        // if another Order has used it first, this receipt becomes NeedsReview, never overdrawn.
        var alreadyCollected=await db.OrderPayments.AnyAsync(p=>p.IdOrder==orderId&&p.Status==LedgerStatus.Confirmed);
        if(!alreadyCollected)await new PromotionUsageService(db,settlement).ReserveAsync(order);
        PromotionMoney.ConfirmForPayment(order,Now,acceptFrozenQuote:alreadyCollected||order.OrderType==OrderType.Delivery);
        await db.SaveChangesAsync(); // Freeze quote before the ledger money guard begins.
        var settings=options.Value.Sandbox;var now=Now;
        var receipt=new OrderPayment{IdOrder=orderId,RequestIdempotencyKey=requestKey,ActorId=actor,CreatedAtUtc=now,
            Status=LedgerStatus.Pending,PaymentMethod=LedgerMethod.Vnpay,PaymentProvider=LedgerProvider.Vnpay,Amount=amount,Evidence=counter?"COUNTER_VNPAY:"+actor:null,
            GoodsSnapshot=order.TotalAmount!.Value,DeliveryFeeSnapshot=order.DeliveryFeeAmount,PromotionSnapshot=order.PromotionDiscountAmount,RedeemSnapshot=order.RedeemAmount.GetValueOrDefault(),
            PointsSnapshot=order.PointsRedeemed.GetValueOrDefault(),PayableSnapshot=order.PayableAmount};
        var attempt=new VnpayPayment{OrderPaymentId=receipt.Id,IdOrder=orderId,CustomerUserId=actor,TxnRef=Guid.NewGuid().ToString("N"),TmnCode=settings.TmnCode,
            Environment="Sandbox",Amount=receipt.Amount,CreatedAtUtc=now,ExpiresAtUtc=now.AddMinutes(options.Value.TimeoutMinutes),State=VnpayState.Pending,OrderInfo="Thanh toan Order "+orderId};
        var url=gateway.BuildUrl(new(attempt.TxnRef,attempt.Amount,attempt.OrderInfo,now,attempt.ExpiresAtUtc,ipAddress));
        db.Add(receipt);db.Add(attempt);await db.SaveChangesAsync();await tx.CommitAsync();return new(attempt.Id,url);
    }
    public async Task<VnpayIpnResult> IpnAsync(IEnumerable<KeyValuePair<string,string[]>> values)
    {
        // Verify before touching the database. No invalid-signature event is trusted/persisted.
        var callback=gateway.Verify(values);if(callback==null)return new("97","Invalid signature or parameters");
        return await AcceptVerifiedAsync(callback,EvidenceSource.Ipn);
    }
    public async Task<VnpayIpnResult> AcceptSandboxReturnAsync(IEnumerable<KeyValuePair<string,string[]>> values)
    {
        if(!SandboxDemoEnabled)throw new InvalidOperationException("Sandbox Return settlement requires Development + Sandbox + SandboxDemo.");
        // Verify the original VNPAY signature. Never call/sign/construct a synthetic IPN.
        var callback=gateway.Verify(values);
        if(callback==null)return new("97","Invalid signature or parameters");
        var fingerprint=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("SANDBOX_RETURN|"+callback.Fingerprint))).ToLowerInvariant();
        return await AcceptVerifiedAsync(callback with{Fingerprint=fingerprint},EvidenceSource.SandboxReturn);
    }
    public async Task<VnpayReturnState> RecoverSandboxReturnAsync(ClaimsPrincipal caller,int orderId,string returnUrl)
    {
        if(!SandboxDemoEnabled)throw new InvalidOperationException("Khôi phục Return chỉ dành cho Development + SandboxDemo + VNPAY Sandbox.");
        if(string.IsNullOrWhiteSpace(returnUrl)||returnUrl.Length>8192||!Uri.TryCreate(returnUrl,UriKind.Absolute,out var uri)||
            !Uri.TryCreate(options.Value.Sandbox.ReturnUrl,UriKind.Absolute,out var configured)||
            !string.Equals(uri.GetLeftPart(UriPartial.Path),configured.GetLeftPart(UriPartial.Path),StringComparison.OrdinalIgnoreCase)||
            uri.UserInfo!=""||uri.Fragment!="")throw new OrderValueException("Dán đúng URL Return gốc của website, lấy từ lịch sử trình duyệt. Không nhập URL cổng thanh toán.");
        var fields=Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query)
            .Select(p=>new KeyValuePair<string,string[]>(p.Key,p.Value.Select(v=>v??"").ToArray())).ToArray();
        var callback=gateway.Verify(fields)??throw new OrderValueException("URL Return thiếu hoặc sai chữ ký; không thay đổi giao dịch.");
        var before=await ReadReturnAsync(caller,callback.TxnRef);
        if(before.OrderId!=orderId||!before.IsDelivery)throw new UnauthorizedAccessException();
        // Original signed evidence only. Existing Pending/NeedsReview, amount, time,
        // ownership and duplicate guards still run; never reconstruct a signed callback.
        await AcceptSandboxReturnAsync(fields);
        return await ReadReturnAsync(caller,callback.TxnRef);
    }
    public async Task<CounterVnpayPage> ReadCounterAsync(ClaimsPrincipal caller,Guid id,string ip)
    {
        await RequireAsync();var p=await db.VnpayPayments.AsNoTracking().SingleOrDefaultAsync(p=>p.Id==id)??throw new UnauthorizedAccessException();
        await CounterOrderAsync(caller,p.IdOrder,false);
        if(!await db.OrderPayments.AnyAsync(r=>r.Id==p.OrderPaymentId&&r.Evidence=="COUNTER_VNPAY:"+p.CustomerUserId))throw new UnauthorizedAccessException();
        var url=p.State==VnpayState.Pending&&p.ReviewReason==null&&Now<p.ExpiresAtUtc?gateway.BuildUrl(new(p.TxnRef,p.Amount,p.OrderInfo,p.CreatedAtUtc,p.ExpiresAtUtc,ip)):null;
        return new(p,url);
    }
    public async Task<VnpayQueryResult> QueryCounterAsync(ClaimsPrincipal caller,Guid id,CancellationToken ct=default)
    {var page=await ReadCounterAsync(caller,id,"127.0.0.1");return await QueryAttemptAsync(page.Payment,false,ct);}
    public async Task<VnpayReturnState> ReadReturnAsync(ClaimsPrincipal caller,string txnRef)
    {
        await RequireAsync();
        if(!System.Text.RegularExpressions.Regex.IsMatch(txnRef??"",@"^[a-f0-9]{32}$"))throw new UnauthorizedAccessException();
        var attempt=await db.VnpayPayments.AsNoTracking().SingleOrDefaultAsync(v=>v.TxnRef==txnRef&&
            v.Environment==options.Value.Environment&&v.TmnCode==options.Value.Sandbox.TmnCode)
            ??throw new UnauthorizedAccessException();
        var order=caller.IsInRole("Customer")?await OwnedAsync(caller,attempt.IdOrder,false):await CounterOrderAsync(caller,attempt.IdOrder,false);
        var receipt=await db.OrderPayments.AsNoTracking().SingleAsync(p=>p.Id==attempt.OrderPaymentId);
        var matches=VnpayStore.Matches(receipt,attempt);
        var received=attempt.ReviewReason==null&&attempt.State==VnpayState.Succeeded&&matches;
        var rows=await db.OrderPayments.AsNoTracking().Where(p=>p.IdOrder==attempt.IdOrder).ToListAsync();
        var summary=PaymentLedgerSummary.Calculate(order,rows,providerEvidence:await VnpayStore.EvidenceAsync(db,rows));
        var delivery=order.OrderType==OrderType.Delivery;
        var proof=delivery?null:(await BookingFinancialEvidence.ReadAsync(db,settlement,order.Booking,[order]))[order.IdOrder];
        var readiness=delivery?(order.PaymentTime.HasValue?OrderReadiness.Paid:BusinessOpen(order)?OrderReadiness.Open:OrderReadiness.Unknown):BookingOrderGuards.GetOrderReadiness(proof!);
        var amountsVerified=summary.Verified&&(delivery||proof!.FinancialDataVerified);
        var fullyPaid=amountsVerified&&summary.FullyCollected&&readiness==OrderReadiness.Paid;
        var activeBooking=!delivery&&BookingOrderGuards.CanEditBooking(BookingOrderGuards.GetBookingLifecycle(order.Booking))&&
            !order.Booking.ServiceEndedAtUtc.HasValue&&order.Booking.Branch?.IsActive==true;
        var failed=matches&&attempt.ReviewReason==null&&(attempt.State is VnpayState.Failed or VnpayState.Expired);
        return new(attempt.IdOrder,order.IdBooking??0,attempt.Id,
            receipt.Evidence?.StartsWith("COUNTER_VNPAY:",StringComparison.Ordinal)==true,received,
            attempt.ReviewReason!=null?"NeedsReview":matches?attempt.State.ToString():"Unverified")
        {
            IsDelivery=delivery,
            TxnRef=attempt.TxnRef,TransactionNo=attempt.TransactionNo,RequestedAmount=attempt.Amount,
            ReceivedAmount=received?receipt.Amount:null,OrderAmountsVerified=amountsVerified,
            OrderPayable=summary.Payable,ConfirmedTotal=summary.Confirmed,HeldTotal=summary.Held,Remaining=summary.Remaining,
            OrderFullyPaid=fullyPaid,CanContinueBooking=received&&fullyPaid&&activeBooking,
            CanRetry=failed&&amountsVerified&&readiness==OrderReadiness.Open&&summary.Held==0&&summary.Confirmed==0&&(activeBooking||delivery&&BusinessOpen(order))
        };
    }
    public async Task<VnpayQueryResult> QueryReturnAsync(ClaimsPrincipal caller,string txnRef,CancellationToken ct)
    {
        if(caller.IsInRole("Customer"))return await QueryAsync(caller,txnRef,ct);
        var state=await ReadReturnAsync(caller,txnRef);
        return state.Counter?await QueryCounterAsync(caller,state.PaymentId,ct):await QueryAsAdminAsync(caller,state.PaymentId,ct);
    }
    public async Task<VnpayQueryResult> QueryAsync(ClaimsPrincipal caller,string txnRef,CancellationToken ct=default)
    {
        await RequireAsync();
        if(!System.Text.RegularExpressions.Regex.IsMatch(txnRef??"",@"^[a-f0-9]{32}$"))throw new UnauthorizedAccessException();
        var user=await CustomerAsync(caller);
        var attempt=await db.VnpayPayments.AsNoTracking().SingleOrDefaultAsync(v=>v.TxnRef==txnRef&&v.Environment=="Sandbox",ct)
            ??throw new UnauthorizedAccessException();
        await OwnedAsync(caller,attempt.IdOrder,false);
        // A customer may verify the counter QR for their own Order, never another customer's.
        if(attempt.CustomerUserId!=user&&!await db.OrderPayments.AnyAsync(p=>p.Id==attempt.OrderPaymentId&&
            p.Evidence=="COUNTER_VNPAY:"+attempt.CustomerUserId,ct))throw new UnauthorizedAccessException();
        var result=await QueryAttemptAsync(attempt,false,ct);
        if(result.Code=="ProviderForbidden")
        {
            logger?.LogWarning("VNPAY QueryDR HTTP 403 for Order {OrderId}; no settlement performed",attempt.IdOrder);
            return new(attempt.IdOrder,"ProviderForbidden","QueryDR bị VNPAY từ chối (HTTP 403). Chưa xác minh khoản thu; liên hệ nhà hàng, không thanh toán lại hoặc đổi phương thức.");
        }
        if(result.Code is "Unverified" or "Unavailable")
            return new(attempt.IdOrder,"Pending","Chưa xác minh được kết quả thanh toán. Vui lòng kiểm tra lại sau hoặc liên hệ nhà hàng; không thanh toán lại.");
        return result;
    }
    public async Task<VnpayQueryResult> QueryAsAdminAsync(ClaimsPrincipal caller,Guid id,CancellationToken ct=default)
    {
        await RequireAsync();
        if(access==null||!await access.RouteAsync(caller,"VnpayTransactions","Query"))throw new UnauthorizedAccessException();
        var branches=await access.BranchesAsync(caller);
        var attempt=await (from v in db.VnpayPayments join o in db.tblOrder on v.IdOrder equals o.IdOrder
            where v.Id==id&&branches.Any(b=>b.IdBranch==(o.OrderType==OrderType.Delivery?o.Delivery!.IdBranch:o.Booking.IdBranch)) select v).AsNoTracking().SingleOrDefaultAsync(ct)??throw new UnauthorizedAccessException();
        return await QueryAttemptAsync(attempt,true,ct);
    }
    private async Task<VnpayQueryResult> QueryAttemptAsync(VnpayPayment attempt,bool force,CancellationToken ct)
    {
        if(!force&&attempt.ReviewReason!=null)return new(attempt.IdOrder,"NeedsReview","Giao dịch có bằng chứng cần xem xét; không tạo giao dịch mới.");
        if(!force&&attempt.State is not(VnpayState.Created or VnpayState.Pending))
        {
            if(attempt.State==VnpayState.Succeeded)
            {
                var receipt=await db.OrderPayments.AsNoTracking().SingleAsync(p=>p.Id==attempt.OrderPaymentId,ct);
                if(!VnpayStore.Matches(receipt,attempt))return new(attempt.IdOrder,"Unverified","Chưa đối chiếu được khoản thu; không thanh toán lại.");
            }
            return new(attempt.IdOrder,attempt.State.ToString(),"Xem trạng thái đã lưu; không tạo giao dịch mới.");
        }
        if(!options.Value.QueryDrEnabled||queryDr==null)return new(attempt.IdOrder,"Unavailable","QueryDR chưa được cấu hình; giữ trạng thái hiện tại.");
        var priorQueries=await db.VnpayIpnEvents.AsNoTracking().Where(e=>e.VnpayPaymentId==attempt.Id&&e.Outcome.StartsWith("QUERYDR_")).Select(e=>e.ReceivedAtUtc).ToListAsync(ct);
        if(priorQueries.Count>=5||priorQueries.Any(t=>Now<t.AddMinutes(5)))
            return new(attempt.IdOrder,"Limited","Đã đạt giới hạn kiểm tra hoặc chưa đủ 5 phút từ lần xác minh trước. Không thanh toán lại.");
        if(!(queryLimit??DefaultQueryLimit).TryBegin(attempt.Id,Now))return new(attempt.IdOrder,"Limited","Kiểm tra tối đa 5 lần mỗi phiên máy chủ, cách nhau ít nhất 5 phút. Không thanh toán lại khi chưa rõ kết quả.");
        VnpayCallback? evidence;
        try{evidence=await queryDr.QueryAsync(attempt,Now,ct);}
        catch(HttpRequestException ex)when(ex.StatusCode==System.Net.HttpStatusCode.Forbidden)
        {return new(attempt.IdOrder,"ProviderForbidden","BLOCKED: VNPAY QueryDR trả HTTP 403. Kiểm tra quyền API/TmnCode và IP máy chủ với VNPAY; chưa xác minh khoản thu, không thanh toán lại.");}
        catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {return new(attempt.IdOrder,"Unverified","Chưa xác minh được QueryDR; không thay đổi thanh toán. Có thể kiểm tra lại theo giới hạn.");}
        if(evidence==null)return new(attempt.IdOrder,"Unverified","QueryDR chưa có kết quả xác minh hợp lệ; không thay đổi thanh toán.");
        await AcceptVerifiedAsync(evidence,EvidenceSource.QueryDr);
        var stored=await db.VnpayPayments.AsNoTracking().SingleAsync(v=>v.Id==attempt.Id,ct);
        var state=stored.ReviewReason!=null?VnpayState.NeedsReview:stored.State;
        if(state==VnpayState.Succeeded)
        {
            var receipt=await db.OrderPayments.AsNoTracking().SingleAsync(p=>p.Id==stored.OrderPaymentId,ct);
            if(!VnpayStore.Matches(receipt,stored))return new(attempt.IdOrder,"Unverified","Chưa đối chiếu được khoản thu; không thanh toán lại.");
        }
        return new(attempt.IdOrder,state.ToString(),state==VnpayState.Succeeded?"Đã xác minh phản hồi QueryDR và hoàn tất theo dữ liệu máy chủ.":"Đã lưu kết quả kiểm tra. Không thanh toán lại nếu đang chờ hoặc cần xem xét.");
    }
    // All sources use the same locks, immutable receipt, idempotency and settlement guards.
    // Signed Return is accepted ONLY by the explicit Development/Sandbox demo entry point.
    private async Task<VnpayIpnResult> AcceptVerifiedAsync(VnpayCallback callback,EvidenceSource source)
    {
        var fromQuery=source==EvidenceSource.QueryDr;
        var fromReturn=source==EvidenceSource.SandboxReturn;
        if(fromReturn&&!SandboxDemoEnabled)throw new InvalidOperationException("Sandbox Return settlement disabled.");
        await RequireAsync();
        var identity=await db.VnpayPayments.AsNoTracking().Where(v=>v.TxnRef==callback.TxnRef&&v.TmnCode==callback.TmnCode&&v.Environment==options.Value.Environment)
            .Select(v=>new{v.Id,v.IdOrder,BookingId=v.Payment.Order.IdBooking}).SingleOrDefaultAsync();
        if(identity==null)return new("01","Order not found");
        await using var tx=await PaymentTransaction.BeginAsync(db);
        if(!tx.SupportsSavepoints)throw new InvalidOperationException("Không thể bảo đảm rollback settlement riêng.");
        if(identity.BookingId is int bookingId)await PaymentTransaction.LockBookingAsync(db,bookingId);
        await PaymentTransaction.LockOrderAsync(db,identity.IdOrder);
        var v=await db.VnpayPayments.SingleAsync(p=>p.Id==identity.Id);
        var p=await db.OrderPayments.SingleAsync(p=>p.Id==v.OrderPaymentId);
        await db.Entry(v).ReloadAsync();await db.Entry(p).ReloadAsync();
        if(await db.VnpayIpnEvents.AnyAsync(e=>e.VnpayPaymentId==v.Id&&e.Fingerprint==callback.Fingerprint))return new("02","Already processed");
        var evt=new VnpayIpnEvent{VnpayPaymentId=v.Id,Fingerprint=callback.Fingerprint,AmountMinor=callback.AmountMinor,
            TransactionNo=callback.TransactionNo.TrimStart('0'),ResponseCode=callback.ResponseCode,TransactionStatus=callback.TransactionStatus,ReceivedAtUtc=Now};
        db.Add(evt);
        async Task SaveEvidenceAsync()
        {
            if(fromQuery&&!evt.Outcome.StartsWith("QUERYDR_",StringComparison.Ordinal))evt.Outcome="QUERYDR_"+evt.Outcome;
            if(fromReturn&&!evt.Outcome.StartsWith("SANDBOX_RETURN_",StringComparison.Ordinal))evt.Outcome="SANDBOX_RETURN_"+evt.Outcome;
            await db.SaveChangesAsync();
        }
        db.VnpayTransitionPaymentId=p.Id;
        try
        {
            // Immutable successful receipts are never downgraded by subsequent callbacks.
            if(v.State==VnpayState.Succeeded)
            {
                if((fromQuery||fromReturn)&&callback.TransactionStatus=="01")
                {evt.Outcome="STALE_PENDING_AFTER_SUCCESS";await SaveEvidenceAsync();await tx.CommitAsync();return new("02","Already confirmed");}
                evt.Outcome=callback.Success&&callback.TransactionNo.TrimStart('0')==v.TransactionNo&&callback.AmountMinor==(long)v.Amount*100&&callback.OrderInfo==v.OrderInfo?
                    "AFTER_SUCCESS_DUPLICATE":"AFTER_SUCCESS_NEEDS_REVIEW";
                if(evt.Outcome=="AFTER_SUCCESS_NEEDS_REVIEW")v.ReviewReason="AFTER_SUCCESS_CONFLICT";
                await SaveEvidenceAsync();await tx.CommitAsync();return new("02","Already confirmed");
            }
            if(fromQuery&&callback.TransactionStatus=="01")
            {evt.Outcome="PENDING_RETAINED";await SaveEvidenceAsync();await tx.CommitAsync();return new("00","Pending retained");}
            var order=await db.tblOrder.Include(o=>o.Booking).ThenInclude(b=>b.Customer).Include(o=>o.Booking).ThenInclude(b=>b.Branch)
                .Include(o=>o.Customer).Include(o=>o.Delivery).ThenInclude(d=>d!.Branch).Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdOrder==v.IdOrder);
            var amountOk=callback.AmountMinor==checked((long)v.Amount*100)&&callback.AmountMinor>0;
            var referenceOk=callback.OrderInfo==v.OrderInfo&&(callback.Currency==null||callback.Currency=="VND")&&p.Amount==v.Amount&&p.IdOrder==v.IdOrder&&
                p.PaymentProvider==LedgerProvider.Vnpay&&p.PaymentMethod==LedgerMethod.Vnpay;
            // Existing table/column names are historical. Outcomes and source-separated
            // fingerprints distinguish real IPN, QUERYDR_ and SANDBOX_RETURN_ evidence.
            v.IpnReceivedAtUtc??=Now;v.ResponseCode=callback.ResponseCode;v.TransactionStatus=callback.TransactionStatus;
            if(!amountOk||!referenceOk)
            {
                Review(v,p,evt,!amountOk?"AMOUNT_MISMATCH":"REFERENCE_MISMATCH");
                await SaveEvidenceAsync();await tx.CommitAsync();return new(!amountOk?"04":"01","Evidence requires review");
            }
            if(v.State==VnpayState.NeedsReview)
            {evt.Outcome="REVIEW_RETAINED";await SaveEvidenceAsync();await tx.CommitAsync();return new("02","Review retained");}
            if(fromReturn&&callback.TransactionStatus=="01")
            {evt.Outcome="PENDING_RETAINED";await SaveEvidenceAsync();await tx.CommitAsync();return new("00","Pending retained");}
            if(!callback.Success)
            {
                if(callback.TransactionStatus!="02"||(!fromQuery&&callback.ResponseCode is not("09" or "10" or "11" or "12" or "13" or "24" or "51" or "65" or "75" or "79")))Review(v,p,evt,"UNRESOLVED_PROVIDER_RESULT");
                else if(v.State is VnpayState.Failed or VnpayState.Expired){evt.Outcome="TERMINAL_FAILURE_RETAINED";}
                else
                {
                    v.State=callback.ResponseCode=="11"?VnpayState.Expired:VnpayState.Failed;p.Status=LedgerStatus.Failed;
                    evt.Outcome=v.State.ToString();
                }
                await SaveEvidenceAsync();
                if(p.Status==LedgerStatus.Failed&&order.OrderType!=OrderType.Delivery)await new PromotionUsageService(db,settlement).ReleaseAsync(order.IdOrder);
                await tx.CommitAsync();return new("00","Result recorded");
            }
            var txno=callback.TransactionNo.TrimStart('0');
            var otherTransaction=txno.Length==0||await db.VnpayPayments.AnyAsync(x=>x.Id!=v.Id&&x.Environment==v.Environment&&x.TmnCode==v.TmnCode&&x.TransactionNo==txno);
            otherTransaction|=await (from e in db.VnpayIpnEvents join attempt in db.VnpayPayments on e.VnpayPaymentId equals attempt.Id
                where attempt.Id!=v.Id&&attempt.Environment==v.Environment&&attempt.TmnCode==v.TmnCode&&e.TransactionNo==txno&&e.ResponseCode=="00"&&e.TransactionStatus=="00" select e.Id).AnyAsync();
            var counter=p.Evidence=="COUNTER_VNPAY:"+v.CustomerUserId;
            var actorOk=false;
            if(counter&&access!=null)
            {
                var staff=await db.tblUser.AsNoTracking().Include(u=>u.Role).SingleOrDefaultAsync(u=>u.IdUser==v.CustomerUserId&&u.IsActive);
                if(staff?.Role!=null)
                {
                    var principal=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,staff.IdUser.ToString()),new(ClaimTypes.Role,staff.Role.RoleName)],"Stored counter initiator"));
                    actorOk=await access.RouteAsync(principal,"PaymentLedger","Vnpay")&&await(await access.BranchesAsync(principal)).AnyAsync(b=>b.IdBranch==order.Booking.IdBranch);
                }
            }
            else actorOk=(order.OrderType==OrderType.Delivery?order.Customer?.IsActive==true&&order.Customer.IdUser==v.CustomerUserId:order.Booking.Customer?.IsActive==true)&&await db.tblUser.AnyAsync(u=>u.IdUser==v.CustomerUserId&&u.IsActive&&u.Role!=null&&u.Role.RoleName=="Customer");
            var invalidBusiness=v.State is VnpayState.Failed or VnpayState.Expired||p.Status!=LedgerStatus.Pending||
                order.PaymentTime.HasValue||!BusinessOpen(order)||otherTransaction||
                !actorOk||
                !callback.PayDateUtc.HasValue||callback.PayDateUtc<v.CreatedAtUtc.AddSeconds(-1)||callback.PayDateUtc>v.ExpiresAtUtc||
                callback.PayDateUtc>Now.AddMinutes(1)||
                await db.tblMomoPayment.AnyAsync(m=>m.IdOrder==order.IdOrder)||
                (await TenderStore.AvailableAsync(db)&&await db.PaymentTenders.AnyAsync(t=>t.IdOrder==order.IdOrder));
            try{OrderMoney.AssertInvariant(order,order.tblOrder_detail,settlement.RedeemUnitVnd);}
            catch(OrderValueException){invalidBusiness=true;}
            invalidBusiness|=p.DeliveryFeeSnapshot!=order.DeliveryFeeAmount||p.PayableSnapshot!=order.PayableAmount||p.GoodsSnapshot!=order.TotalAmount||p.PromotionSnapshot!=order.PromotionDiscountAmount||
                p.RedeemSnapshot!=order.RedeemAmount.GetValueOrDefault()||p.PointsSnapshot!=order.PointsRedeemed.GetValueOrDefault();
            if(invalidBusiness)
            {
                Review(v,p,evt,"SUCCESS_NOT_ALLOCATABLE");await SaveEvidenceAsync();await tx.CommitAsync();return new("00","Receipt requires review");
            }
            // Persist received metadata/audit first. Savepoint rolls back ALL core point/promo/header
            // mutations if a domain guard rejects settlement, retaining genuine receipt evidence.
            v.TransactionNo=txno;evt.Outcome="VERIFIED_RECEIVED";await SaveEvidenceAsync();
            await tx.CreateSavepointAsync("BeforeVnpaySettlement");
            try
            {
                v.State=VnpayState.Succeeded;v.ConfirmedAtUtc=Now;p.Status=LedgerStatus.Confirmed;p.ConfirmedAtUtc=v.ConfirmedAtUtc;
                await db.SaveChangesAsync();
                var rows=await db.OrderPayments.AsNoTracking().Where(r=>r.IdOrder==order.IdOrder).ToListAsync();
                var summary=PaymentLedgerSummary.Calculate(order,rows,providerEvidence:await VnpayStore.EvidenceAsync(db,rows));
                if(!summary.Verified||summary.Held!=0)throw new OrderValueException("Ledger receipts are not verified or still held.");
                if(summary.FullyCollected)
                {
                    if(order.IdCustomer is int customerId)await PaymentTransaction.LockCardAsync(db,customerId);
                    db.LedgerSettlementOrderId=order.IdOrder;
                    var combined=rows.Where(r=>r.Status==LedgerStatus.Confirmed).Select(r=>r.PaymentMethod).Distinct().Count()>1;
                    await settlement.MarkOrderPaidAsync(order,OrderPaymentService.HeaderPrefix+(combined?"Kết hợp":"VNPAY"),BookingSchedule.VietnamTime(Now));
                }
                // A verified partial receipt is final for that transaction. The Order stays
                // unpaid; points/promotion redemption happen only at full collection.
                await db.SaveChangesAsync();await tx.CommitAsync();return new("00",summary.FullyCollected?"Confirm success":"Partial receipt confirmed");
            }
            catch(Exception ex)when(ex is OrderValueException or PaymentNeedsReviewException)
            {
                await tx.RollbackToSavepointAsync("BeforeVnpaySettlement");db.ChangeTracker.Clear();
                var stored=await db.VnpayPayments.SingleAsync(x=>x.Id==identity.Id);
                var receipt=await db.OrderPayments.SingleAsync(x=>x.Id==stored.OrderPaymentId);
                // The received event remains append-only; this metadata explains allocation failure.
                stored.State=VnpayState.NeedsReview;stored.ConfirmedAtUtc=null;stored.ReviewReason="SETTLEMENT_GUARD";
                receipt.Status=LedgerStatus.ReceivedUnallocated;receipt.ConfirmedAtUtc=null;
                await db.SaveChangesAsync();await tx.CommitAsync();return new("00","Receipt requires review");
            }
            finally{db.LedgerSettlementOrderId=null;}
        }
        finally{db.VnpayTransitionPaymentId=null;}
    }
    private static void Review(VnpayPayment v,OrderPayment p,VnpayIpnEvent evt,string reason)
    {v.State=VnpayState.NeedsReview;v.ConfirmedAtUtc=null;v.ReviewReason=reason;p.Status=LedgerStatus.NeedsReview;p.ConfirmedAtUtc=null;evt.Outcome=reason;}
    private static bool BusinessOpen(tblOrder order)=>order.OrderType==OrderType.Delivery
        ?order.Delivery is {PaymentChoice:DeliveryPaymentChoice.Vnpay,State:DeliveryState.AwaitingAcceptance}&&order.Booking==null&&order.IdBooking==null&&order.IdTable==null&&
            !order.HasVoidMarker&&!order.TimeOut.HasValue&&order.Delivery.Branch?.IsActive==true
        :!MomoSettlementService.IsClosed(order)&&order.Booking?.Branch?.IsActive==true&&order.Booking.PrePayment.GetValueOrDefault()==0&&order.Booking.IdCustomer==order.IdCustomer;
}
