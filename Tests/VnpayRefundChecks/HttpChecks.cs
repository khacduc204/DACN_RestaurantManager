using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static class HttpChecks
{
    public static async Task RunAsync(Action<bool,string> check)
    {
        var options=new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("RefundHttp_"+Guid.NewGuid()).Options;var now=DateTime.UtcNow;var vId=Guid.NewGuid();var receiptId=Guid.NewGuid();
        await using(var db=new KDContext(options))
        {
            db.AddRange(new tblRole{IdRole=1,RoleName="Admin"},new tblRole{IdRole=2,RoleName="Manager"},new tblRole{IdRole=3,RoleName="Customer"},new tblRole{IdRole=4,RoleName="Staff"},
                new tblUser{IdUser=11,IdRole=1,UserName="fake-admin",Password="synthetic",IsActive=true},new tblUser{IdUser=12,IdRole=1,UserName="other-branch-admin",Password="synthetic",IsActive=true},
                new tblUser{IdUser=14,IdRole=2,UserName="fake-manager",Password="synthetic",IsActive=true},new tblUser{IdUser=15,IdRole=4,UserName="fake-staff",Password="synthetic",IsActive=true},new tblUser{IdUser=20,IdRole=3,UserName="fake-customer",Password="synthetic",IsActive=true},
                new tblBranch{IdBranch=1,BranchName="Fixture 1",IsActive=true},new tblBranch{IdBranch=2,BranchName="Fixture 2",IsActive=true},new tblCustomer{IdCustomer=1,IdUser=20,FullName="Synthetic",IsActive=true});
            foreach(var uid in new[]{11,12,14,15})db.Add(new tblUserBranch{IdUser=uid,IdBranch=uid==12?2:1,IsActive=true,AssignedAtUtc=now});
            foreach(var role in new[]{1,2,4})foreach(var key in new[]{"booking.manage","booking.manage.refund","booking.manage.reconcile"})db.Add(new tblRolePermission{IdRole=role,PermissionKey=key,IsAllowed=true});
            var order=new tblOrder{IdOrder=1,IdCustomer=1,Booking=new(){IdBooking=1,IdCustomer=1,IdBranch=1,IdStatus=1,isActive=true},IdBooking=1,TotalAmount=9000,OriginalAmount=9000,PaymentTime=now,PaymentMethod="Ledger / VNPAY",Status=1,IsPristineDraft=false};db.Add(order);
            db.Add(new OrderPayment{Id=receiptId,IdOrder=1,ActorId=20,Amount=9000,GoodsSnapshot=9000,PayableSnapshot=9000,CreatedAtUtc=now.AddMinutes(-1),ConfirmedAtUtc=now,Status=LedgerStatus.Confirmed,PaymentProvider=LedgerProvider.Vnpay,PaymentMethod=LedgerMethod.Vnpay});
            db.Add(new VnpayPayment{Id=vId,OrderPaymentId=receiptId,IdOrder=1,CustomerUserId=20,Amount=9000,CreatedAtUtc=now.AddMinutes(-1),ExpiresAtUtc=now.AddMinutes(14),ConfirmedAtUtc=now,IpnReceivedAtUtc=now,TmnCode="FIXTURE1",TxnRef=new string('a',32),State=VnpayState.Succeeded,TransactionNo="10001",ResponseCode="00",TransactionStatus="00"});
            await db.SaveChangesAsync();
        }
        var settings=new VnpayOptions{Enabled=true,QueryDrEnabled=true,RefundEnabled=true,QueryDrServerIp="127.0.0.1",Sandbox=new(){TmnCode="FIXTURE1",HashSecret="SYNTHETIC-ONLY",PaymentUrl="https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html"}};
        var b=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{ApplicationName=typeof(VnpayTransactionsController).Assembly.GetName().Name,EnvironmentName="RefundOfflineHttp",ContentRootPath=Directory.GetCurrentDirectory()});
        b.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");b.Services.AddLogging(l=>l.ClearProviders());b.Services.AddScoped<KDContext>(_=>new KDContext(options));
        b.Services.AddSingleton(Options.Create(settings));b.Services.AddSingleton(Options.Create(new PaymentLedgerOptions{Enabled=true}));b.Services.AddSingleton<TimeProvider>(TimeProvider.System);b.Services.AddHttpContextAccessor();b.Services.AddScoped<AccessControl>();
        b.Services.AddScoped<IVnpayGateway,VnpayProtocol>();b.Services.AddScoped<VnpayPaymentService>();b.Services.AddScoped<VnpayRefundService>();b.Services.AddScoped<IMembershipService,MembershipService>();b.Services.AddSingleton<IMomoPaymentService,NoMomo>();b.Services.AddScoped<MomoSettlementService>();
        b.Services.AddSingleton<IVnpayRefundClient,NoRefund>();b.Services.AddSingleton<IVnpayQueryDrClient,NoQuery>();b.Services.AddSingleton<VnpayQueryDrLimit>();
        b.Services.AddAuthentication("Fake").AddScheme<AuthenticationSchemeOptions,FakeAuth>("Fake",_=>{});b.Services.AddAuthorization();
        b.Services.AddControllersWithViews().AddApplicationPart(typeof(VnpayTransactionsController).Assembly).ConfigureApplicationPartManager(m=>m.FeatureProviders.Add(new OnlyAdmin()));
        await using var app=b.Build();app.UseRouting();app.UseAuthentication();app.UseAuthorization();app.MapGet("/csrf",(HttpContext c,IAntiforgery a)=>a.GetAndStoreTokens(c).RequestToken);app.MapControllerRoute("admin","{area:exists}/{controller}/{action=Index}/{id?}");await app.StartAsync();
        try
        {
            using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
            void Actor(string id){client.DefaultRequestHeaders.Remove("X-Fake-Actor");if(id!="")client.DefaultRequestHeaders.Add("X-Fake-Actor",id);}
            async Task<HttpResponseMessage> Post(bool csrf=true)
            {var data=new Dictionary<string,string>{{"id",vId.ToString()},{"full","true"},{"reason","synthetic refund reason"},{"requestKey",Guid.NewGuid().ToString()},{"confirmed","true"}};if(csrf)data["__RequestVerificationToken"]=await client.GetStringAsync("/csrf");return await client.PostAsync("/Admin/VnpayTransactions/Refund",new FormUrlEncodedContent(data));}
            Actor("11");check((await Post(false)).StatusCode==HttpStatusCode.BadRequest,"HTTP refund CSRF required");
            check((await client.GetAsync("/Admin/VnpayTransactions/Refund?id="+vId)).StatusCode==HttpStatusCode.MethodNotAllowed,"HTTP GET cannot refund");
            foreach(var actor in new[]{"12","14","15","20"}){Actor(actor);check((await Post()).StatusCode==HttpStatusCode.Forbidden,"HTTP wrong branch/role refund denied: "+actor);}
            Actor("11");var page=await client.GetAsync("/Admin/VnpayTransactions/Details?id="+vId);var html=await page.Content.ReadAsStringAsync();check(page.StatusCode==HttpStatusCode.OK&&html.Contains("requestKey")&&html.Contains("confirmed"),"HTTP admin Razor renders confirmation/refund form");
            var query=await client.PostAsync("/Admin/VnpayTransactions/Query",new FormUrlEncodedContent(new Dictionary<string,string>{{"id",vId.ToString()},{"__RequestVerificationToken",await client.GetStringAsync("/csrf")}}));check(query.StatusCode==HttpStatusCode.Redirect,"HTTP authorized Admin Query uses shared service with no-network client");
            Actor("12");check((await client.GetAsync("/Admin/VnpayTransactions/Details?id="+vId)).StatusCode==HttpStatusCode.NotFound,"HTTP branch IDOR details denied");
            Actor("11");check((await client.GetAsync("/Admin/VnpayTransactions?state=255")).StatusCode==HttpStatusCode.BadRequest,"HTTP invalid enum filter rejected");
            // Provider evidence + contra-entry on in-memory only; no SQL transaction claims.
            await using(var db=new KDContext(options))
            {
                var refund=new VnpayRefund{Id=Guid.NewGuid(),VnpayPaymentId=vId,OrderPaymentId=receiptId,IdOrder=1,Amount=1000,CapturedSnapshot=9000,TransactionType="03",Reason="synthetic",RequestKey=Guid.NewGuid(),RequestId=Guid.NewGuid().ToString("N"),ActorId=11,CreatedAtUtc=now,CompletedAtUtc=now,State=VnpayRefundState.Succeeded,ResponseCode="00",TransactionStatus="00",ProviderTransactionNo="20001"};
                // Test-only reflection supplies the private service transition token. Never used by a runtime controller.
                typeof(KDContext).GetProperty("VnpayRefundTransitionId",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(db,refund.Id);
                db.Add(refund);db.Add(new VnpayRefundAudit{RefundId=refund.Id,Fingerprint=new string('a',64),Outcome="SUCCEEDED",AmountDelta=-1000,RecordedAtUtc=now});await db.SaveChangesAsync();
            }
            await using(var db=new KDContext(options))
            {
                check(!await new RestaurantStatisticsService(db).Paid(db.tblBranch).AnyAsync(o=>o.Id==1),"prepaid booking excluded before service ends");
                var booking=await db.tblBooking.SingleAsync(x=>x.IdBooking==1);
                booking.IdStatus=4; booking.isActive=false; booking.ServiceEndedAtUtc=now;
                await db.SaveChangesAsync();
                var revenue=await new RestaurantStatisticsService(db).Paid(db.tblBranch).Where(o=>o.Id==1).SumAsync(o=>o.Revenue);check(revenue==8000,"net order revenue deducts successful refund once");
                check((await db.OrderPayments.SingleAsync()).Amount==9000&&(await db.tblOrder.SingleAsync()).PaymentTime==now,"refund leaves receipt, Paid and original money intact");
                var audit=await db.VnpayRefundAudits.SingleAsync();audit.AmountDelta=-9000;var denied=false;try{await db.SaveChangesAsync();}catch(InvalidOperationException){denied=true;}check(denied,"refund audit mutation denied");
            }
        }
        finally{await app.StopAsync();}
    }
    sealed class FakeAuth(IOptionsMonitor<AuthenticationSchemeOptions> o,ILoggerFactory l,UrlEncoder e):AuthenticationHandler<AuthenticationSchemeOptions>(o,l,e)
    {protected override Task<AuthenticateResult> HandleAuthenticateAsync(){var id=Request.Headers["X-Fake-Actor"].ToString();if(id=="")return Task.FromResult(AuthenticateResult.NoResult());var role=id is "11" or "12"?"Admin":id=="14"?"Manager":id=="15"?"Staff":"Customer";return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,role)],Scheme.Name)),Scheme.Name)));}}
    sealed class OnlyAdmin:IApplicationFeatureProvider<ControllerFeature>{public void PopulateFeature(IEnumerable<ApplicationPart> p,ControllerFeature f){foreach(var c in f.Controllers.Where(c=>c.AsType()!=typeof(VnpayTransactionsController)).ToArray())f.Controllers.Remove(c);}}
    sealed class NoRefund:IVnpayRefundClient{public Task<VnpayRefundEvidence?> SendAsync(VnpayPayment p,VnpayRefund r,CancellationToken ct=default)=>throw new Exception("Must not send in HTTP authorization test");}
    sealed class NoQuery:IVnpayQueryDrClient{public Task<VnpayCallback?> QueryAsync(VnpayPayment p,DateTime now,CancellationToken ct=default)=>Task.FromResult<VnpayCallback?>(null);}
    sealed class NoMomo:IMomoPaymentService
    {
        public string PartnerCode=>"fake";public string? ConfigurationError()=>"No network";public bool ValidateCallback(KD_Restaurant.Services.Models.MomoCallbackModel c)=>false;
        public Task<KD_Restaurant.Services.Models.MomoQueryResult?> QueryPaymentAsync(string id,CancellationToken ct=default)=>throw new Exception("No network");
        public Task<KD_Restaurant.Services.Models.MomoPaymentResult> CreatePaymentAsync(KD_Restaurant.Services.Models.MomoPaymentRequest r,CancellationToken ct=default)=>throw new Exception("No network");
    }
}
