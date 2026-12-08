using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Encodings.Web;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static class QueryDrChecks
{
    private const string Secret="P32-QUERYDR-SYNTHETIC-NOT-A-MERCHANT-SECRET";
    private static string Hmac(string text)=>Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(Secret),Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static string Txno(VnpayPayment a)=>(BitConverter.ToUInt64(a.Id.ToByteArray(),0)%90000000000000+10000000000000).ToString(CultureInfo.InvariantCulture);
    private static string Local(DateTime t)=>t.AddHours(7).ToString("yyyyMMddHHmmss",CultureInfo.InvariantCulture);
    private static Dictionary<string,string> Response(VnpayPayment a,string status="00",string code="00")=>new()
    {
        ["vnp_ResponseId"]=Guid.NewGuid().ToString("N"),["vnp_Command"]="querydr",["vnp_ResponseCode"]=code,["vnp_Message"]="Offline synthetic response",
        ["vnp_TmnCode"]=a.TmnCode,["vnp_TxnRef"]=a.TxnRef,["vnp_Amount"]=((long)a.Amount*100).ToString(),["vnp_BankCode"]="NCB",
        ["vnp_PayDate"]=Local(a.CreatedAtUtc.AddSeconds(1)),["vnp_TransactionNo"]=Txno(a),["vnp_TransactionType"]="01",
        ["vnp_TransactionStatus"]=status,["vnp_OrderInfo"]=a.OrderInfo,["vnp_PromotionCode"]="",["vnp_PromotionAmount"]=""
    };
    private static string Signed(Dictionary<string,string> d)
    {
        // Independent explicit field sequence from official QueryDR response specification.
        var data=$"{d["vnp_ResponseId"]}|{d["vnp_Command"]}|{d["vnp_ResponseCode"]}|{d["vnp_Message"]}|{d["vnp_TmnCode"]}|{d["vnp_TxnRef"]}|{d["vnp_Amount"]}|{d["vnp_BankCode"]}|{d["vnp_PayDate"]}|{d["vnp_TransactionNo"]}|{d["vnp_TransactionType"]}|{d["vnp_TransactionStatus"]}|{d["vnp_OrderInfo"]}|{d["vnp_PromotionCode"]}|{d["vnp_PromotionAmount"]}";
        d["vnp_SecureHash"]=Hmac(data);return JsonSerializer.Serialize(d);
    }
    private static IEnumerable<KeyValuePair<string,string[]>> Ipn(VnpayPayment a)
    {
        var d=new Dictionary<string,string>{["vnp_TmnCode"]=a.TmnCode,["vnp_TxnRef"]=a.TxnRef,["vnp_Amount"]=((long)a.Amount*100).ToString(),["vnp_OrderInfo"]=a.OrderInfo,["vnp_TransactionNo"]=Txno(a),["vnp_ResponseCode"]="00",["vnp_TransactionStatus"]="00",["vnp_PayDate"]=Local(a.CreatedAtUtc.AddSeconds(1))};
        d["vnp_SecureHash"]=Hmac(string.Join("&",d.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>WebUtility.UrlEncode(p.Key)+"="+WebUtility.UrlEncode(p.Value))));
        return d.Select(p=>new KeyValuePair<string,string[]>(p.Key,[p.Value])).ToArray();
    }
    public static async Task RunAsync(DbContextOptions<KDContext> dbOptions)
    {
        var count=0;void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);count++;Console.WriteLine("PASS: "+label);}
        var settings=SyntheticOptions();
        var flag=Options.Create(new PaymentLedgerOptions{Enabled=true});var options=Options.Create(settings);var clock=new FixtureClock();
        var gateway=new VnpayProtocol(options);var limit=new VnpayQueryDrLimit();
        var owner=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"20"),new(ClaimTypes.Role,"Customer")],"offline"));
        MomoSettlementService Settlement(KDContext db)=>new(db,new NoNetworkMomo(),new MembershipService(db));
        VnpayQueryDrClient Client(Func<Dictionary<string,string>,Task<string>> reply)=>new(new HttpClient(new CaptureHandler(reply)),options);
        VnpayPaymentService Service(KDContext db,IVnpayQueryDrClient? client=null,VnpayQueryDrLimit? throttle=null)=>new(db,Settlement(db),gateway,options,flag,clock,client,throttle??limit);
        var fake=new VnpayPayment{Id=Guid.NewGuid(),TmnCode="FIXTURE1",TxnRef=new string('a',32),Environment="Sandbox",Amount=100000,CreatedAtUtc=clock.Now.UtcDateTime,OrderInfo="Synthetic offline query"};
        var requestChecked=false;
        var verified=await Client(req=>
        {
            var expected=$"{req["vnp_RequestId"]}|2.1.0|querydr|FIXTURE1|{fake.TxnRef}|{Local(fake.CreatedAtUtc)}|{Local(clock.Now.UtcDateTime)}|127.0.0.1|{fake.OrderInfo}";
            requestChecked=req["vnp_SecureHash"]==Hmac(expected)&&req["vnp_RequestId"].Length==32;
            return Task.FromResult(Signed(Response(fake)));
        }).QueryAsync(fake,clock.Now.UtcDateTime);
        Check(requestChecked&&verified is{Success:true,AmountMinor:10000000},"request pipe checksum, stored create-date UTC+7, JSON POST and verified response");
        foreach(var mutation in new[]{"hash","merchant","reference","refund","amount-format","status-missing","success-no-date"})
        {
            var d=Response(fake);switch(mutation)
            {case "merchant":d["vnp_TmnCode"]="OTHER123";break;case "reference":d["vnp_TxnRef"]=new string('b',32);break;case "refund":d["vnp_TransactionType"]="02";break;case "amount-format":d["vnp_Amount"]="bad";break;case "status-missing":d["vnp_TransactionStatus"]="";break;case "success-no-date":d["vnp_PayDate"]="";break;}
            var body=Signed(d);if(mutation=="hash")body=body.Replace(d["vnp_SecureHash"],new string('0',128));
            var result=await Client(_=>Task.FromResult(body)).QueryAsync(fake,clock.Now.UtcDateTime);
            Check(mutation=="success-no-date"?result?.PayDateUtc==null:result==null,"protocol rejects/retains incomplete evidence: "+mutation);
        }
        var pending=await Client(_=>Task.FromResult(Signed(Response(fake,"01")))).QueryAsync(fake,clock.Now.UtcDateTime);
        Check(pending is{Success:false,ResponseCode:"00"},"QueryDR response 00 alone is not payment success");
        var notFound=await Client(_=>Task.FromResult(Signed(Response(fake,"01","91")))).QueryAsync(fake,clock.Now.UtcDateTime);
        Check(notFound==null,"not-found query never becomes a failure/payment receipt");
        var duplicateBody=Signed(Response(fake));duplicateBody=duplicateBody[..^1]+",\"vnp_ResponseCode\":\"00\"}";
        Check(await Client(_=>Task.FromResult(duplicateBody)).QueryAsync(fake,clock.Now.UtcDateTime)==null,"duplicate JSON property rejected");
        var budget=new VnpayQueryDrLimit();var budgetId=Guid.NewGuid();var t=clock.Now.UtcDateTime;
        Check(budget.TryBegin(budgetId,t)&&!budget.TryBegin(budgetId,t.AddSeconds(299))&&budget.TryBegin(budgetId,t.AddMinutes(5)),"retry interval enforced at five minutes");
        Check(budget.TryBegin(budgetId,t.AddMinutes(10))&&budget.TryBegin(budgetId,t.AddMinutes(15))&&budget.TryBegin(budgetId,t.AddMinutes(20))&&!budget.TryBegin(budgetId,t.AddMinutes(25)),"five-query budget enforced");
        settings.Environment="Production";var denied=false;try{await Client(_=>throw new Exception("Must not reach transport")).QueryAsync(fake,t);}catch(InvalidOperationException){denied=true;}settings.Environment="Sandbox";
        Check(denied,"Production query rejected before transport");

        // Exact P32 fixture preflight is performed by Program before this method. Add fake rows only.
        async Task<VnpayPayment> NewAttempt(bool promotion=false)
        {
            await using var db=new LedgerFixture(dbOptions);
            var b=new tblBooking{IdBranch=1,IdCustomer=1,IdStatus=1,isActive=true,BookingDate=DateTime.Today,TimeSlot="18:00",Email="querydr@example.invalid",Note="P32 QueryDR offline fixture"};
            var o=new tblOrder{Booking=b,IdCustomer=1,OrderDate=DateTime.Now,Status=1,TotalAmount=100000,OriginalAmount=100000,IsPristineDraft=false};
            o.tblOrder_detail.Add(new(){Quantity=1,PriceSale=100000,OriginalPrice=100000,Amount=100000});db.Add(o);await db.SaveChangesAsync();
            if(promotion)
            {
                var code="P32Q"+Guid.NewGuid().ToString("N")[..12];db.Add(new tblPromotion{Code=code,Name="QueryDR synthetic",DiscountType=PromotionDiscountType.FixedAmount,FixedAmount=10000,ApplyToAllBranches=true,StartAtUtc=DateTime.UtcNow.AddDays(-1),EndAtUtc=DateTime.UtcNow.AddDays(1),CreatedAtUtc=DateTime.UtcNow,MaxTotalUses=10,MaxUsesPerCustomer=10});await db.SaveChangesAsync();
                await new OrderPromotionService(db,Settlement(db)).ApplyAsync(o.IdOrder,code);
            }
            // Production quote creation uses current UTC; do not keep a fixture clock older than it.
            clock.Now=DateTimeOffset.UtcNow;
            await Service(db).StartAsync(owner,o.IdOrder,Guid.NewGuid(),"127.0.0.1");
            return await db.VnpayPayments.AsNoTracking().SingleAsync(v=>v.IdOrder==o.IdOrder);
        }
        async Task<VnpayQueryResult> Query(VnpayPayment a,string response,VnpayQueryDrLimit? throttle=null)
        {await using var db=new LedgerFixture(dbOptions);return await Service(db,Client(_=>Task.FromResult(response)),throttle).QueryAsync(owner,a.TxnRef);}
        var a=await NewAttempt(true);var successBody=Signed(Response(a));var resultPaid=await Query(a,successBody);
        Check(resultPaid.Code=="Succeeded","verified QueryDR settles through existing ledger engine");
        await Query(a,successBody);
        await using(var db=new LedgerFixture(dbOptions))
        {
            await Service(db).IpnAsync(Ipn(a));
        }
        await using(var db=new LedgerFixture(dbOptions))
        {
            var o=await db.tblOrder.SingleAsync(o=>o.IdOrder==a.IdOrder);
            Check(o.PaymentTime.HasValue&&o.PayableAmount==90000&&await db.OrderPayments.CountAsync(p=>p.IdOrder==a.IdOrder&&p.Status==LedgerStatus.Confirmed)==1,"repeated query and later IPN do not collect twice");
            Check(await db.tblPointHistory.CountAsync(h=>h.ReferenceId==a.IdOrder&&h.ChangeType=="Earn")==1&&await db.tblPromotionUsage.CountAsync(u=>u.IdOrder==a.IdOrder&&u.State==PromotionUsageState.Redeemed)==1,"points and promotion consumed exactly once");
            Check(await db.VnpayIpnEvents.AnyAsync(e=>e.VnpayPaymentId==a.Id&&e.Outcome=="QUERYDR_VERIFIED_RECEIVED"),"QueryDR provenance retained in append-only legacy audit");
            Check(await new RestaurantStatisticsService(db).Paid(db.tblBranch).Where(o=>o.Id==a.IdOrder).SumAsync(o=>o.Revenue)==90000,"revenue reflects single verified receipt");
        }
        foreach(var kind in new[]{"pending","failure","amount","signature","nodate","late"})
        {
            var item=await NewAttempt();var d=Response(item,kind=="pending"?"01":kind=="failure"?"02":"00");
            if(kind=="amount")d["vnp_Amount"]="1";if(kind=="nodate")d["vnp_PayDate"]="";
            var body=Signed(d);if(kind=="signature")body=body.Replace(d["vnp_SecureHash"],new string('0',128));
            if(kind=="late"){await using var db=new LedgerFixture(dbOptions);var bid=await db.tblOrder.Where(o=>o.IdOrder==item.IdOrder).Select(o=>o.IdBooking).SingleAsync();var b=await db.tblBooking.SingleAsync(b=>b.IdBooking==bid);b.ServiceEndedAtUtc=DateTime.UtcNow;await db.SaveChangesAsync();}
            var q=await Query(item,body);
            await using var verify=new LedgerFixture(dbOptions);
            var stored=await verify.VnpayPayments.SingleAsync(v=>v.Id==item.Id);var o=await verify.tblOrder.SingleAsync(o=>o.IdOrder==item.IdOrder);
            var expected=kind is "pending" or "signature"?VnpayState.Pending:kind=="failure"?VnpayState.Failed:VnpayState.NeedsReview;
            Check(stored.State==expected&&!o.PaymentTime.HasValue&&!await verify.tblPointHistory.AnyAsync(h=>h.ReferenceId==item.IdOrder),"SQL non-paid state and no points: "+kind);
            if(kind=="pending")Check((await Query(item,body,new VnpayQueryDrLimit())).Code=="Limited","authenticated QueryDR audit enforces cooldown across limiter instances/restarts");
        }
        var race=await NewAttempt();var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var racedQuery=Task.Run(async()=>{await using var db=new LedgerFixture(dbOptions);return await Service(db,Client(async _=>{entered.SetResult();await release.Task;return Signed(Response(race));})).QueryAsync(owner,race.TxnRef);});
        await entered.Task;
        await using(var db=new LedgerFixture(dbOptions)){await Service(db).IpnAsync(Ipn(race));}
        release.SetResult();await racedQuery;
        await using(var db=new LedgerFixture(dbOptions))
        {
            Check(await db.OrderPayments.CountAsync(p=>p.IdOrder==race.IdOrder&&p.Status==LedgerStatus.Confirmed)==1&&await db.tblPointHistory.CountAsync(h=>h.ReferenceId==race.IdOrder&&h.ChangeType=="Earn")==1,"in-flight QueryDR versus IPN settles once");
            var evt=await db.VnpayIpnEvents.FirstAsync(e=>e.VnpayPaymentId==race.Id);evt.Outcome="tampered";var blocked=false;try{await db.SaveChangesAsync();}catch(InvalidOperationException){blocked=true;}Check(blocked,"audit remains immutable");
        }
        var conflict=await NewAttempt();var conflictEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var conflictRelease=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var conflictingQuery=Task.Run(async()=>{await using var db=new LedgerFixture(dbOptions);return await Service(db,Client(async _=>{conflictEntered.SetResult();await conflictRelease.Task;var d=Response(conflict);d["vnp_Amount"]="1";return Signed(d);})).QueryAsync(owner,conflict.TxnRef);});
        await conflictEntered.Task;await using(var db=new LedgerFixture(dbOptions)){await Service(db).IpnAsync(Ipn(conflict));}conflictRelease.SetResult();
        Check((await conflictingQuery).Code=="NeedsReview","conflicting query arriving after successful IPN displays review, never false verified success");
        await using(var db=new LedgerFixture(dbOptions))
        {
            Check((await Service(db).QueryAsync(owner,conflict.TxnRef)).Code=="NeedsReview"&&await db.OrderPayments.CountAsync(p=>p.IdOrder==conflict.IdOrder&&p.Status==LedgerStatus.Confirmed)==1,"review persists while successful receipt remains immutable");
        }
        var concurrent=await NewAttempt();var networkCalls=0;var shared=new VnpayQueryDrLimit();
        async Task QueryConcurrent(){await using var db=new LedgerFixture(dbOptions);await Service(db,Client(_=>{Interlocked.Increment(ref networkCalls);return Task.FromResult(Signed(Response(concurrent,"01")));}),shared).QueryAsync(owner,concurrent.TxnRef);}
        await Task.WhenAll(QueryConcurrent(),QueryConcurrent());Check(networkCalls==1,"concurrent checks issue one transport call");
        await using(var db=new LedgerFixture(dbOptions))
        {
            var rid=await db.tblRole.MaxAsync(r=>r.IdRole)+1;var uid=await db.tblUser.MaxAsync(u=>u.IdUser)+1;
            db.Add(new tblRole{IdRole=rid,RoleName="Staff"});db.Add(new tblUser{IdUser=uid,IdRole=rid,UserName="p32-manual-"+Guid.NewGuid().ToString("N")[..8],Password="SYNTHETIC-NOT-A-LOGIN",IsActive=true});
            db.Add(new tblUserBranch{IdUser=uid,IdBranch=1,IsActive=true,AssignedAtUtc=DateTime.UtcNow});
            foreach(var key in new[]{"booking.manage","booking.manage.settle"})db.Add(new tblRolePermission{IdRole=rid,PermissionKey=key,IsAllowed=true});
            var o=new tblOrder{Booking=new(){IdBranch=1,IdCustomer=1,IdStatus=1,isActive=true,BookingDate=DateTime.Today,TimeSlot="18:00",Email="manual-p32@example.invalid"},IdCustomer=1,OrderDate=DateTime.Now,Status=1,TotalAmount=100000,OriginalAmount=100000,IsPristineDraft=false};
            o.tblOrder_detail.Add(new(){Quantity=1,PriceSale=100000,OriginalPrice=100000,Amount=100000});db.Add(o);await db.SaveChangesAsync();
            var actor=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,uid.ToString()),new(ClaimTypes.Role,"Staff")],"offline"));
            var config=new ConfigurationBuilder().Build();var manual=new OrderPaymentService(db,new AccessControl(db,config),Settlement(db),flag,clock);
            await manual.ConfirmAsync(actor,o.IdOrder,LedgerMethod.Cash,40000,Guid.NewGuid(),true,null);
            await manual.ConfirmAsync(actor,o.IdOrder,LedgerMethod.BankTransfer,60000,Guid.NewGuid(),true,"synthetic bank receipt verified");
            await using var verify=new LedgerFixture(dbOptions);
            Check((await verify.tblOrder.SingleAsync(x=>x.IdOrder==o.IdOrder)).PaymentTime.HasValue&&await verify.OrderPayments.CountAsync(p=>p.IdOrder==o.IdOrder&&p.Status==LedgerStatus.Confirmed)==2&&await verify.tblPointHistory.CountAsync(h=>h.ReferenceId==o.IdOrder&&h.ChangeType=="Earn")==1,"manual Cash + BankTransfer remains valid and separate from online checkout");
        }
        await RunHttpAsync(dbOptions,settings,await NewAttempt(),Check);
        Console.WriteLine($"PASS: {count} focused QueryDR protocol/SQL/HTTP checks. Synthetic HttpMessageHandler only; exact P32 LocalDB, no DDL/migration/provider network. Not Sandbox acceptance.");
    }

    private static VnpayOptions SyntheticOptions()=>new(){Enabled=true,QueryDrEnabled=true,QueryDrServerIp="127.0.0.1",Sandbox=new(){PaymentUrl="https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html",TmnCode="FIXTURE1",HashSecret=Secret,ReturnUrl="https://p32-offline.example/Vnpay/Return",IpnUrl="https://p32-offline.example/Vnpay/Ipn"}};
    public static async Task RunHttpOnlyAsync(DbContextOptions<KDContext> dbOptions)
    {
        await using var db=new LedgerFixture(dbOptions);
        var attempt=await db.VnpayPayments.AsNoTracking().Where(v=>v.Environment=="Sandbox"&&v.TmnCode=="FIXTURE1"&&v.CustomerUserId==20&&v.State==VnpayState.Pending&&!db.VnpayIpnEvents.Any(e=>e.VnpayPaymentId==v.Id)).OrderByDescending(v=>v.CreatedAtUtc).FirstAsync();
        var count=0;await RunHttpAsync(dbOptions,SyntheticOptions(),attempt,(ok,label)=>{if(!ok)throw new Exception("FAIL: "+label);count++;Console.WriteLine("PASS: "+label);});
        Console.WriteLine($"PASS: {count} QueryDR HTTP checks refreshed with a distinct active Customer; synthetic transport, exact P32 fixture only.");
    }

    private sealed class CaptureHandler(Func<Dictionary<string,string>,Task<string>> reply):HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.Method!=HttpMethod.Post||request.RequestUri?.AbsoluteUri!=VnpayQueryDrClient.SandboxEndpoint)throw new Exception("Unexpected HTTP destination/method");
            var input=JsonSerializer.Deserialize<Dictionary<string,string>>(await request.Content!.ReadAsStringAsync(ct))!;
            return new(HttpStatusCode.OK){Content=new StringContent(await reply(input),Encoding.UTF8,"application/json")};
        }
    }

    private static async Task RunHttpAsync(DbContextOptions<KDContext> dbOptions,VnpayOptions settings,VnpayPayment attempt,Action<bool,string> check)
    {
        int otherCustomerUser;
        await using(var db=new LedgerFixture(dbOptions))
        {
            otherCustomerUser=await db.tblUser.MaxAsync(u=>u.IdUser)+1;
            var customer=await db.tblCustomer.MaxAsync(c=>c.IdCustomer)+1;
            db.Add(new tblUser{IdUser=otherCustomerUser,IdRole=3,UserName="p32-other-"+Guid.NewGuid().ToString("N")[..8],Password="SYNTHETIC-NOT-A-LOGIN",IsActive=true});
            db.Add(new tblCustomer{IdCustomer=customer,IdUser=otherCustomerUser,FullName="P32 other synthetic customer",IsActive=true});await db.SaveChangesAsync();
        }
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{ApplicationName=typeof(VnpayController).Assembly.GetName().Name,EnvironmentName="P32QueryDrOffline",ContentRootPath=Directory.GetCurrentDirectory()});
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");builder.Services.AddLogging(l=>l.ClearProviders());
        builder.Services.AddScoped<KDContext>(_=>new LedgerFixture(dbOptions));builder.Services.AddSingleton(Options.Create(settings));builder.Services.AddSingleton(Options.Create(new PaymentLedgerOptions{Enabled=true}));
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);builder.Services.AddHttpContextAccessor();builder.Services.AddScoped<AccessControl>();
        builder.Services.AddScoped<IMembershipService,MembershipService>();builder.Services.AddSingleton<IMomoPaymentService,NoNetworkMomo>();builder.Services.AddScoped<MomoSettlementService>();
        builder.Services.AddScoped<IVnpayGateway,VnpayProtocol>();builder.Services.AddSingleton<VnpayQueryDrLimit>();builder.Services.AddScoped<VnpayPaymentService>();
        builder.Services.AddSingleton<IVnpayQueryDrClient>(new VnpayQueryDrClient(new HttpClient(new CaptureHandler(_=>Task.FromResult(Signed(Response(attempt,"01"))))),Options.Create(settings)));
        builder.Services.AddAuthentication("Fake").AddScheme<AuthenticationSchemeOptions,FakeAuth>("Fake",_=>{});builder.Services.AddAuthorization();
        builder.Services.AddControllersWithViews().AddApplicationPart(typeof(VnpayController).Assembly).AddApplicationPart(typeof(HostViewsMarker).Assembly).ConfigureApplicationPartManager(m=>m.FeatureProviders.Add(new VnpayOnlyFeatureProvider()));
        builder.Services.Configure<RazorViewEngineOptions>(o=>o.ViewLocationFormats.Insert(0,"/SandboxViews/{0}.cshtml"));
        await using var app=builder.Build();app.UseRouting();app.UseAuthentication();app.UseAuthorization();app.MapGet("/csrf",(HttpContext h,IAntiforgery anti)=>anti.GetAndStoreTokens(h).RequestToken);app.MapControllerRoute("vnpay","Vnpay/{action=Index}",new{controller="Vnpay"});
        await app.StartAsync();
        try
        {
            using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
            void Actor(string id){client.DefaultRequestHeaders.Remove("X-P32-Actor");client.DefaultRequestHeaders.Add("X-P32-Actor",id);}
            Actor("20");var token=await client.GetStringAsync("/csrf");
            async Task<HttpResponseMessage> Post(bool csrf=true)=>await client.PostAsync("/Vnpay/Query",new FormUrlEncodedContent(csrf?new Dictionary<string,string>{{"txnRef",attempt.TxnRef},{"__RequestVerificationToken",token},{"amount","1"},{"actorId","999"}}:new Dictionary<string,string>{{"txnRef",attempt.TxnRef}}));
            check((await Post(false)).StatusCode==HttpStatusCode.BadRequest,"HTTP Query POST requires CSRF");
            check((await client.GetAsync("/Vnpay/Query?txnRef="+attempt.TxnRef)).StatusCode==HttpStatusCode.MethodNotAllowed,"HTTP GET cannot query or settle");
            Actor(otherCustomerUser.ToString());token=await client.GetStringAsync("/csrf");check((await Post()).StatusCode==HttpStatusCode.NotFound,"HTTP distinct active Customer denied access to another owner's attempt");
            Actor("staff");token=await client.GetStringAsync("/csrf");check((await Post()).StatusCode==HttpStatusCode.Forbidden,"HTTP staff cannot use customer query endpoint");
            Actor("20");token=await client.GetStringAsync("/csrf");var q=await Post();check(q.StatusCode==HttpStatusCode.OK&&(await q.Content.ReadAsStringAsync()).Contains("Pending"),"HTTP verified pending retains state; client amount/actor ignored");
            var repeated=await Post();check((await repeated.Content.ReadAsStringAsync()).Contains("Limited"),"HTTP repeat query is limited");
            var returned=await client.GetAsync("/Vnpay/Return?"+string.Join("&",Ipn(attempt).Select(p=>WebUtility.UrlEncode(p.Key)+"="+WebUtility.UrlEncode(p.Value[0]))));
            var html=await returned.Content.ReadAsStringAsync();check(returned.StatusCode==HttpStatusCode.OK&&html.Contains("data-auto-query=\"true\""),"HTTP signed Return renders automatic CSRF POST form");
            await using var db=new LedgerFixture(dbOptions);check(!(await db.tblOrder.SingleAsync(o=>o.IdOrder==attempt.IdOrder)).PaymentTime.HasValue,"HTTP Return GET does not settle");
        }
        finally{await app.StopAsync();}
    }
    private sealed class FakeAuth(IOptionsMonitor<AuthenticationSchemeOptions> o,ILoggerFactory l,UrlEncoder e):AuthenticationHandler<AuthenticationSchemeOptions>(o,l,e)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {var id=Request.Headers["X-P32-Actor"].ToString();if(id=="")return Task.FromResult(AuthenticateResult.NoResult());return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,id=="staff"?"Staff":"Customer")],Scheme.Name)),Scheme.Name)));}
    }
}
