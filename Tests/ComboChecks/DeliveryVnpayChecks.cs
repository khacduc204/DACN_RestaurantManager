using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
namespace KD_Restaurant.Tests;

internal static class DeliveryVnpayChecks
{
    public static async Task<int> RunAsync(DbContextOptions<KDContext> opts,int ownerId,int managerId,int branchId,int dishId,int comboId)
    {
        int count=0;void Check(bool yes,string name){if(!yes)throw new Exception(name);count++;Console.WriteLine("PASS: delivery VNPAY "+name);}
        async Task Deny(Func<Task> work,string name){try{await work();}catch(Exception e)when(e is OrderValueException or UnauthorizedAccessException){Check(true,name);return;}throw new Exception("Expected denial: "+name);}
        var target=new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(new KDContext(opts).Database.GetConnectionString());
        if(target.DataSource!=@"(localdb)\MSSQLLocalDB"||!target.InitialCatalog.StartsWith("KD_DeliveryCod_Test_"))throw new Exception("Wrong fixture");
        var config=new ConfigurationBuilder().AddInMemoryCollection().Build();
        var settings=Microsoft.Extensions.Options.Options.Create(new VnpayOptions{Enabled=true,RefundEnabled=true,QueryDrEnabled=true,QueryDrServerIp="192.0.2.10",SandboxDemo=true,
            Sandbox=new(){TmnCode="FIXTURE1",HashSecret="synthetic-delivery-only-secret",PaymentUrl="https://sandbox.vnpayment.vn/paymentv2/vpcpay.html",ReturnUrl="https://merchant.example/Vnpay/Return",IpnUrl="https://merchant.example/Vnpay/Ipn"}});
        var flags=Microsoft.Extensions.Options.Options.Create(new PaymentLedgerOptions{Enabled=true});
        ClaimsPrincipal Caller(int id,string role)=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)],"fixture"));
        var owner=Caller(ownerId,"Customer");var manager=Caller(managerId,"Manager");
        var query=new QueryStub();var refund=new RefundStub();var protocol=new VnpayProtocol(settings);
        MomoSettlementService Settlement(KDContext db)=>new(db,new NoNetwork(),new MembershipService(db));
        DeliveryOrderService Delivery(KDContext db)=>new(db,new AccessControl(db,config),new MembershipService(db),Settlement(db),flags,TimeProvider.System,settings);
        VnpayPaymentService Payment(KDContext db)=>new(db,Settlement(db),protocol,settings,flags,TimeProvider.System,query,new VnpayQueryDrLimit(),new AccessControl(db,config),hostEnvironment:new DevEnvironment());
        async Task<T> With<T>(Func<KDContext,Task<T>> work){await using var db=new KDContext(opts);return await work(db);}
        async Task<int> Create(bool points=false)=>await With(async db=>await Delivery(db).CreateAsync(owner,new(){RequestKey=Guid.NewGuid(),BranchId=branchId,RecipientName="Synthetic Vnpay",Phone="0000000000",Address="Fixture only",PaymentChoice=DeliveryPaymentChoice.Vnpay,Points=points?1:0},[new(){IdCombo=comboId,Quantity=1}]));
        async Task<VnpayPayment> Attempt(int id)=>await With(db=>db.VnpayPayments.AsNoTracking().SingleAsync(v=>v.IdOrder==id));
        async Task<Dictionary<string,string[]>> Signed(VnpayPayment p,string code="00",string status="00",long? amount=null,string? txno=null)
        {
            var values=new Dictionary<string,string[]>{["vnp_TmnCode"]=["FIXTURE1"],["vnp_TxnRef"]=[p.TxnRef],["vnp_Amount"]=[(amount??(long)p.Amount*100).ToString()],
                ["vnp_OrderInfo"]=[p.OrderInfo],["vnp_TransactionNo"]=[txno??Math.Abs(BitConverter.ToInt64(Guid.NewGuid().ToByteArray(),0)).ToString()],
                ["vnp_ResponseCode"]=[code],["vnp_TransactionStatus"]=[status],["vnp_PayDate"]=[DateTime.UtcNow.AddHours(7).ToString("yyyyMMddHHmmss")],["vnp_BankCode"]=["NCB"]};
            using var encoded=new FormUrlEncodedContent(values.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>new KeyValuePair<string,string>(p.Key,p.Value[0])));
            values["vnp_SecureHash"]=[Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(settings.Value.Sandbox.HashSecret),Encoding.UTF8.GetBytes(await encoded.ReadAsStringAsync()))).ToLowerInvariant()];return values;
        }
        var id=await Create();var key=Guid.NewGuid();
        await With(async db=>{await Payment(db).StartAsync(owner,id,key,"127.0.0.1");return 0;});
        await With(async db=>{await Payment(db).StartAsync(owner,id,key,"127.0.0.1");Check(await db.OrderPayments.CountAsync(p=>p.IdOrder==id)==1,"intent replay creates one Pending receipt including shipping");return 0;});
        await Deny(()=>With(async db=>{await Payment(db).StartAsync(owner,id,Guid.NewGuid(),"127.0.0.1");return 0;}),"Pending blocks another intent");
        var attempt=await Attempt(id);var success=await Signed(attempt);
        await With(async db=>{var controller=new KD_Restaurant.Controllers.VnpayController(Payment(db),protocol,settings,flags){ControllerContext=new(){HttpContext=new DefaultHttpContext{User=owner}}};
            settings.Value.SandboxDemo=false;
            controller.HttpContext.Request.QueryString=QueryString.Create(success.Select(x=>new KeyValuePair<string,string?>(x.Key,x.Value[0])));
            try{Check(await controller.Return() is ViewResult&&!((await db.tblOrder.FindAsync(id))!.PaymentTime.HasValue),"Return without explicit SandboxDemo never settles delivery");}
            finally{settings.Value.SandboxDemo=true;}return 0;});
        var bad=await Signed(attempt);bad["vnp_SecureHash"]=[new string('0',128)];
        Check((await With(db=>Payment(db).IpnAsync(bad))).RspCode=="97","invalid signature rejected before settlement");
        await Task.WhenAll(With(db=>Payment(db).IpnAsync(success)),With(db=>Payment(db).IpnAsync(success)));
        await With(async db=>{var o=await Delivery(db).ReadAsync(owner,id);Check(o.PaymentTime.HasValue&&o.Delivery!.State==DeliveryState.AwaitingAcceptance&&o.IdBooking==null,"IPN settles without Booking and without changing delivery state");
            Check(await db.OrderPayments.CountAsync(p=>p.IdOrder==id)==1&&await db.VnpayIpnEvents.CountAsync(e=>e.VnpayPaymentId==attempt.Id)==1,"concurrent duplicate IPN posts once");
            var ret=await Payment(db).ReadReturnAsync(owner,attempt.TxnRef);Check(ret.IsDelivery&&ret.OrderFullyPaid&&!ret.CanContinueBooking,"Return model routes delivery correctly");return 0;});
        var returnId=await Create();await With(async db=>{await Payment(db).StartAsync(owner,returnId,Guid.NewGuid(),"127.0.0.1");return 0;});var returnAttempt=await Attempt(returnId);
        var signedReturn=await Signed(returnAttempt);
        await Task.WhenAll(With(db=>Payment(db).AcceptSandboxReturnAsync(signedReturn)),With(db=>Payment(db).AcceptSandboxReturnAsync(signedReturn)));
        await With(async db=>{var o=await Delivery(db).ReadAsync(owner,returnId);Check(o.PaymentTime.HasValue&&o.PaymentMethod=="Ledger / VNPAY"&&o.Delivery!.State==DeliveryState.AwaitingAcceptance,"signed Sandbox Return settles Delivery through Ledger without IPN or QueryDR");
            Check(await db.VnpayIpnEvents.CountAsync(e=>e.VnpayPaymentId==returnAttempt.Id)==1&&await db.VnpayIpnEvents.AnyAsync(e=>e.VnpayPaymentId==returnAttempt.Id&&e.Outcome.StartsWith("SANDBOX_RETURN_")),"concurrent Return records one source-labelled audit");
            var controller=new KD_Restaurant.Controllers.VnpayController(Payment(db),protocol,settings,flags){ControllerContext=new(){HttpContext=new DefaultHttpContext{User=owner}}};
            controller.TempData=new TempDataDictionary(controller.HttpContext,new TempDataStub());
            controller.HttpContext.Request.QueryString=QueryString.Create(signedReturn.Select(x=>new KeyValuePair<string,string?>(x.Key,x.Value[0])));
            var redirect=(RedirectToActionResult)await controller.Return();Check(redirect.ControllerName=="Delivery"&&redirect.ActionName=="Details"&&controller.TempData.ContainsKey("DeliverySuccess"),"refreshed Return redirects owner to delivery details with success Alert");return 0;});
        await With(db=>Payment(db).IpnAsync(signedReturn));
        await With(async db=>{Check(await db.OrderPayments.CountAsync(p=>p.IdOrder==returnId)==1&&await db.tblPointHistory.CountAsync(p=>p.ReferenceId==returnId&&p.ChangeType=="Earn")==1,"late IPN after Sandbox Return never duplicates receipt or points");
            var o=await Delivery(db).ReadAsync(owner,returnId);
            foreach(var state in new[]{DeliveryState.Accepted,DeliveryState.Preparing,DeliveryState.OutForDelivery,DeliveryState.Delivered})
                await Delivery(db).TransitionAsync(manager,returnId,state,Guid.NewGuid(),Convert.ToBase64String(o.Delivery!.RowVersion),null,true);
            Check(o.TimeOut.HasValue&&o.Delivery!.State==DeliveryState.Delivered,"Admin can complete paid Sandbox Delivery normally");return 0;});
        var recoveryId=await Create();await With(async db=>{await Payment(db).StartAsync(owner,recoveryId,Guid.NewGuid(),"127.0.0.1");return 0;});var recover=await Attempt(recoveryId);
        var recoverFields=await Signed(recover);var recoveryUrl=settings.Value.Sandbox.ReturnUrl+QueryString.Create(recoverFields.Select(x=>new KeyValuePair<string,string?>(x.Key,x.Value[0])));
        var recovered=await With(db=>Payment(db).RecoverSandboxReturnAsync(owner,recoveryId,recoveryUrl));Check(recovered.OrderFullyPaid,"old Pending recovers only from original valid signed Return URL");
        await Deny(()=>With(db=>Payment(db).RecoverSandboxReturnAsync(owner,id,recoveryUrl)),"recovery rejects Return from another Order");
        var pendingId=await Create();await With(async db=>{await Payment(db).StartAsync(owner,pendingId,Guid.NewGuid(),"127.0.0.1");return 0;});var pending=await Attempt(pendingId);
        var pendingReturn=await Signed(pending,"00","01");await With(db=>Payment(db).AcceptSandboxReturnAsync(pendingReturn));
        Check((await Attempt(pendingId)).State==VnpayState.Pending,"authenticated Pending Return stays Pending");
        var badReturn=await Signed(pending);badReturn["vnp_SecureHash"]=[new string('0',128)];
        Check((await With(db=>Payment(db).AcceptSandboxReturnAsync(badReturn))).RspCode=="97","Sandbox Return rejects invalid signature");
        var mismatchReturn=await Signed(pending,amount:1);await With(db=>Payment(db).AcceptSandboxReturnAsync(mismatchReturn));
        Check((await Attempt(pendingId)).State==VnpayState.NeedsReview,"Sandbox Return rejects signed amount mismatch without Paid");
        var failureReturnId=await Create();await With(async db=>{await Payment(db).StartAsync(owner,failureReturnId,Guid.NewGuid(),"127.0.0.1");return 0;});var fr=await Attempt(failureReturnId);
        var cancelled=await Signed(fr,"24","02");await With(db=>Payment(db).AcceptSandboxReturnAsync(cancelled));
        Check((await With(db=>Payment(db).ReadAsync(owner,failureReturnId))).CanStart,"verified cancellation Return releases failed intent for safe retry");
        await With(async db=>{var o=await Delivery(db).ReadAsync(owner,failureReturnId);await Delivery(db).TransitionAsync(owner,failureReturnId,DeliveryState.Cancelled,Guid.NewGuid(),Convert.ToBase64String(o.Delivery!.RowVersion),"Verified cancellation Return",false);return 0;});
        var lateReturn=await Signed(fr);await With(db=>Payment(db).AcceptSandboxReturnAsync(lateReturn));
        Check(!await With(async db=>(await db.tblOrder.FindAsync(failureReturnId))!.PaymentTime.HasValue),"late success Return cannot revive cancelled Delivery");
        await With(async db=>{var production=new VnpayPaymentService(db,Settlement(db),protocol,settings,flags,TimeProvider.System,hostEnvironment:new DevEnvironment{EnvironmentName="Production"});
            bool blocked=false;try{await production.AcceptSandboxReturnAsync(signedReturn);}catch(InvalidOperationException){blocked=true;}Check(blocked,"Production host refuses Sandbox Return settlement even when flag is true");return 0;});
        var pointId=await Create(true);await With(async db=>{await Payment(db).StartAsync(owner,pointId,Guid.NewGuid(),"127.0.0.1");return 0;});var pointAttempt=await Attempt(pointId);
        var pointCb=await Signed(pointAttempt);await With(db=>Payment(db).IpnAsync(pointCb));
        await With(async db=>{var o=await db.tblOrder.FindAsync(pointId);Check(o!.PaymentTime.HasValue&&o.PointsRedeemed==1&&o.PointsEarned==19,"shipping excluded from earned points; redemption once at full settlement");return 0;});
        var failedId=await Create();await With(async db=>{await Payment(db).StartAsync(owner,failedId,Guid.NewGuid(),"127.0.0.1");return 0;});var failed=await Attempt(failedId);
        var fail=await Signed(failed,"24","02");await With(db=>Payment(db).IpnAsync(fail));
        await With(async db=>{var o=await Delivery(db).ReadAsync(owner,failedId);await Delivery(db).TransitionAsync(owner,failedId,DeliveryState.Cancelled,Guid.NewGuid(),Convert.ToBase64String(o.Delivery!.RowVersion),"Synthetic cancellation",false);return 0;});
        var late=await Signed(failed);await With(db=>Payment(db).IpnAsync(late));
        Check(await With(async db=>!(await db.tblOrder.FindAsync(failedId))!.PaymentTime.HasValue&&(await db.OrderDeliveries.SingleAsync(d=>d.IdOrder==failedId)).State==DeliveryState.Cancelled),"late success after cancellation stays review, never reopens or pays Order");
        var mismatchId=await Create();await With(async db=>{await Payment(db).StartAsync(owner,mismatchId,Guid.NewGuid(),"127.0.0.1");return 0;});var mismatch=await Attempt(mismatchId);
        await With(async db=>await Payment(db).IpnAsync(await Signed(mismatch,amount:1)));
        Check((await Attempt(mismatchId)).State==VnpayState.NeedsReview,"signed amount mismatch holds review");
        var queryId=await Create();await With(async db=>{await Payment(db).StartAsync(owner,queryId,Guid.NewGuid(),"127.0.0.1");return 0;});var qp=await Attempt(queryId);
        query.Forbidden=true;var blocked=await With(db=>Payment(db).QueryAsync(owner,qp.TxnRef));
        Check(blocked.Code=="ProviderForbidden"&&blocked.Message.Contains("403")&&!await With(async db=>(await db.tblOrder.FindAsync(queryId))!.PaymentTime.HasValue),"QueryDR HTTP 403 remains explicit blocker without settlement");query.Forbidden=false;
        query.Value=protocol.Verify(await Signed(qp));await With(db=>Payment(db).QueryAsync(owner,qp.TxnRef));
        Check(await With(async db=>(await db.tblOrder.FindAsync(queryId))!.PaymentTime.HasValue&&await db.VnpayIpnEvents.AnyAsync(e=>e.VnpayPaymentId==qp.Id&&e.Outcome.StartsWith("QUERYDR_"))),"QueryDR uses shared verified settlement and source-specific audit");
        // Refund tests use a separate synthetic customer without membership: existing policy blocks earned/redeemed points.
        int refundOwner=0,adminId=0;await With(async db=>{var role=await db.tblRole.SingleAsync(r=>r.RoleName=="Customer");var u=new tblUser{IdRole=role.IdRole,UserName="delivery-refund-fixture",Password="synthetic-only",IsActive=true};db.Add(u);await db.SaveChangesAsync();refundOwner=u.IdUser;db.Add(new tblCustomer{IdUser=u.IdUser,FullName="Synthetic refund",IsActive=true});
            db.Add(new tblRole{IdRole=4,RoleName="Admin"});await db.SaveChangesAsync();var adminUser=new tblUser{IdRole=4,UserName="refund-admin-fixture",Password="synthetic-only",IsActive=true};db.Add(adminUser);await db.SaveChangesAsync();adminId=adminUser.IdUser;return 0;});
        var refundConfig=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["Security:SuperAdminUserIds:0"]=adminId.ToString()}).Build();var admin=Caller(adminId,"Admin");
        var refundPrincipal=Caller(refundOwner,"Customer");
        var refundId=await With(db=>Delivery(db).CreateAsync(refundPrincipal,new(){RequestKey=Guid.NewGuid(),BranchId=branchId,RecipientName="Fixture refund",Phone="0000000000",Address="Synthetic",PaymentChoice=DeliveryPaymentChoice.Vnpay},[new(){IdMenuItem=dishId,Quantity=1}]));
        await With(async db=>{await Payment(db).StartAsync(refundPrincipal,refundId,Guid.NewGuid(),"127.0.0.1");return 0;});var rp=await Attempt(refundId);await With(async db=>await Payment(db).IpnAsync(await Signed(rp)));
        VnpayRefundService Refund(KDContext db)=>new(db,new AccessControl(db,refundConfig),refund,settings,flags,TimeProvider.System);
        var refundKey=Guid.NewGuid();await With(db=>Refund(db).RefundAsync(admin,rp.Id,false,50000,"Synthetic partial refund",refundKey));
        await With(db=>Refund(db).RefundAsync(admin,rp.Id,false,50000,"Synthetic partial refund",refundKey));Check(refund.Calls==1,"refund replay sends once");
        await With(async db=>{var controller=new KD_Restaurant.Areas.Admin.Controllers.VnpayTransactionsController(db,new AccessControl(db,refundConfig),Payment(db),Refund(db),settings,flags)
            {ControllerContext=new(){HttpContext=new DefaultHttpContext{User=admin}}};
            var detail=(ViewResult)await controller.Details(rp.Id);Check(((VnpayAdminDetail)detail.Model!).IsDelivery,"Admin transaction Details queries delivery without Booking or Include cycle");
            var list=(ViewResult)await controller.Index(refundId.ToString(),null,null,null);Check(((VnpayAdminList)list.Model!).Rows.Any(r=>r.Payment.Id==rp.Id),"Admin transaction list includes authorized delivery branch");return 0;});
        await With(async db=>{var stats=new RestaurantStatisticsService(db);var row=await stats.Paid(db.tblBranch).SingleAsync(r=>r.Id==refundId);Check(row.Revenue==rp.Amount-50000&&row.DeliveryFee==30000,"successful partial refund reduces goods revenue, not delivery fee twice");return 0;});
        var fullId=await With(db=>Delivery(db).CreateAsync(refundPrincipal,new(){RequestKey=Guid.NewGuid(),BranchId=branchId,RecipientName="Fixture full refund",Phone="0000000000",Address="Synthetic",PaymentChoice=DeliveryPaymentChoice.Vnpay},[new(){IdMenuItem=dishId,Quantity=1}]));
        await With(async db=>{await Payment(db).StartAsync(refundPrincipal,fullId,Guid.NewGuid(),"127.0.0.1");return 0;});var fullPayment=await Attempt(fullId);await With(async db=>await Payment(db).IpnAsync(await Signed(fullPayment)));
        await With(db=>Refund(db).RefundAsync(admin,fullPayment.Id,true,0,"Synthetic full refund",Guid.NewGuid()));
        await With(async db=>{var o=await Delivery(db).ReadAsync(refundPrincipal,fullId);await Delivery(db).TransitionAsync(manager,fullId,DeliveryState.Cancelled,Guid.NewGuid(),Convert.ToBase64String(o.Delivery!.RowVersion),"Fully refunded cancellation",true);
            var row=await new RestaurantStatisticsService(db).Paid(db.tblBranch).SingleAsync(r=>r.Id==fullId);
            Check(row.Revenue==0&&row.DeliveryFee==0&&o.PaymentTime.HasValue&&!o.HasVoidMarker,"verified full refund permits audited cancellation; original receipt survives and net goods/fee are zero");return 0;});
        Check(DeliveryRefundAllocation.Calculate(130000,30000,115000)==(100000L,15000L),"cumulative refund allocation handles partial shipping exactly");
        refund.Unknown=true;await With(db=>Refund(db).RefundAsync(admin,rp.Id,false,10000,"Synthetic unknown refund",Guid.NewGuid()));
        await Deny(()=>With(db=>Refund(db).RefundAsync(admin,rp.Id,false,10000,"Synthetic blocked refund",Guid.NewGuid())),"Unknown refund blocks resending or new refund");
        await Deny(()=>With(db=>Refund(db).RefundAsync(admin,pointAttempt.Id,true,0,"Points guard refund",Guid.NewGuid())),"refund preserves point policy");
        Console.WriteLine($"Delivery VNPAY focused checks: {count}; retained synthetic LocalDB only, no network.");return count;
    }
    private sealed class QueryStub:IVnpayQueryDrClient {public VnpayCallback? Value;public bool Forbidden;public Task<VnpayCallback?> QueryAsync(VnpayPayment p,DateTime now,CancellationToken ct=default)=>Forbidden?throw new HttpRequestException("Synthetic forbidden",null,System.Net.HttpStatusCode.Forbidden):Task.FromResult(Value);}
    private sealed class TempDataStub:ITempDataProvider
    {public IDictionary<string,object> LoadTempData(HttpContext context)=>new Dictionary<string,object>();public void SaveTempData(HttpContext context,IDictionary<string,object> values){}}
    private sealed class RefundStub:IVnpayRefundClient {public int Calls;public bool Unknown;public Task<VnpayRefundEvidence?> SendAsync(VnpayPayment p,VnpayRefund r,CancellationToken ct=default){Calls++;return Task.FromResult<VnpayRefundEvidence?>(Unknown?null:new(VnpayRefundState.Succeeded,"00","00",Math.Abs(BitConverter.ToInt64(Guid.NewGuid().ToByteArray(),0)).ToString(),Guid.NewGuid().ToString("N")));}}
    private sealed class DevEnvironment:Microsoft.AspNetCore.Hosting.IWebHostEnvironment
    {public string EnvironmentName{get;set;}="Development";public string ApplicationName{get;set;}="Fixture";public string ContentRootPath{get;set;}="";public string WebRootPath{get;set;}="";public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider{get;set;}=new Microsoft.Extensions.FileProviders.NullFileProvider();public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider{get;set;}=new Microsoft.Extensions.FileProviders.NullFileProvider();}
}
