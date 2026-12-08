using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

internal static class HttpChecks
{
    public static async Task RunAsync(DbContextOptions<KDContext> options,IConfiguration config,IOptions<PaymentLedgerOptions> enabled,FixtureClock clock,int orderId,Guid receipt,Action<bool,string> check)
    {
        var b=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{ApplicationName=typeof(PaymentLedgerController).Assembly.GetName().Name,EnvironmentName="P31OfflineHttp",ContentRootPath=Directory.GetCurrentDirectory()});
        b.Configuration.AddConfiguration(config);b.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");b.Services.AddLogging();
        b.Services.AddScoped<KDContext>(_=>new LedgerFixture(options));b.Services.AddSingleton(enabled);b.Services.AddSingleton<TimeProvider>(clock);
        b.Services.AddScoped<AccessControl>();b.Services.AddHttpContextAccessor();b.Services.AddScoped<IMembershipService,MembershipService>();b.Services.AddSingleton<IMomoPaymentService,NoNetworkMomo>();b.Services.AddScoped<MomoSettlementService>();b.Services.AddScoped<OrderPaymentService>();
        // Current Ledger controller requires the provider dependency even when
        // testing only Cash/BankTransfer. Outbound VNPAY stays disabled here.
        b.Services.AddSingleton<IOptions<VnpayOptions>>(Options.Create(new VnpayOptions{Enabled=false}));
        b.Services.AddScoped<IVnpayGateway,VnpayProtocol>();b.Services.AddScoped<VnpayPaymentService>();
        b.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions,Auth>("Fixture",_=>{});b.Services.AddAuthorization();b.Services.AddScoped<IAuthorizationHandler,PermissionHandler>();
        b.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(PaymentLedgerController).Assembly);
        await using var app=b.Build();app.UseRouting();app.UseAuthentication();app.UseAuthorization();
        app.MapGet("/fixture-csrf",(HttpContext h,IAntiforgery a)=>a.GetAndStoreTokens(h).RequestToken);
        app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");await app.StartAsync();
        try
        {
            using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
            void Caller(int id){client.DefaultRequestHeaders.Remove("X-Fixture-User");client.DefaultRequestHeaders.Add("X-Fixture-User",id.ToString());}
            string Field(string html,string name)=>WebUtility.HtmlDecode(Regex.Match(html,"name=\""+name+"\"[^>]*value=\"([^\"]*)\"").Groups[1].Value);
            var path="/Admin/PaymentLedger?orderId="+orderId;
            check((await client.GetAsync(path)).StatusCode==HttpStatusCode.Unauthorized,"HTTP anonymous denied");
            Caller(11);var page=await client.GetStringAsync(path);
            check(page.Contains("name=\"revision\"")&&page.Contains("name=\"reason\"")&&page.Contains("name=\"evidence\""),"HTTP Razor eligible adjustment form renders");
            check(!page.Contains("name=\"amount\"")&&!page.Contains("name=\"actorId\""),"HTTP adjustment form no editable amount or actor");
            var payload=new Dictionary<string,string>{["orderId"]=orderId.ToString(),["paymentId"]=receipt.ToString(),["method"]="1",["revision"]="0",["requestKey"]=Guid.NewGuid().ToString(),["reason"]="Synthetic HTTP correction",["evidence"]="checked synthetic reference",["__RequestVerificationToken"]=Field(page,"__RequestVerificationToken"),["amount"]="1",["actorId"]="20",["confirmedAtUtc"]="2000-01-01"};
            async Task<HttpResponseMessage> Post(Dictionary<string,string> data)=>await client.PostAsync("/Admin/PaymentLedger/Adjust",new FormUrlEncodedContent(data));
            var bad=new Dictionary<string,string>(payload);bad.Remove("__RequestVerificationToken");check((await Post(bad)).StatusCode==HttpStatusCode.BadRequest,"HTTP POST antiforgery enforced");
            check((await client.GetAsync("/Admin/PaymentLedger/Adjust?orderId="+orderId)).StatusCode==HttpStatusCode.MethodNotAllowed,"HTTP GET cannot adjust");
            bad=new(payload){["reason"]=" "};check((await Post(bad)).StatusCode==HttpStatusCode.BadRequest,"HTTP blank reason rejected");
            check((await Post(payload)).StatusCode==HttpStatusCode.OK,"HTTP valid adjustment uses service");
            check((await Post(payload)).StatusCode==HttpStatusCode.OK,"HTTP repeated request idempotent");
            await using(var db=new LedgerFixture(options))
            {var audit=await db.OrderPaymentAdjustments.SingleAsync(a=>a.IdOrder==orderId);check(audit.Amount==500000&&audit.ActorId==11&&audit.Revision==1&&audit.OriginalConfirmedAtUtc!=new DateTime(2000,1,1),"HTTP client amount/actor/time ignored, audit authoritative");}
            foreach(var who in new[]{15,16,20})
            {
                Caller(who);var token=await client.GetStringAsync("/fixture-csrf");bad=new(payload){["__RequestVerificationToken"]=token,["requestKey"]=Guid.NewGuid().ToString()};
                check((await Post(bad)).StatusCode==HttpStatusCode.Forbidden,"HTTP valid-CSRF wrong branch/permission/customer denied: "+who);
            }
            Caller(16);page=await client.GetStringAsync(path);check(!page.Contains("name=\"revision\"")&&WebUtility.HtmlDecode(page).Contains("Không có quyền điều chỉnh"),"HTTP UI specific missing-permission notice");
            Caller(11);DateTime first;await using(var db=new LedgerFixture(options))first=(await db.OrderPayments.FindAsync(receipt))!.ConfirmedAtUtc!.Value;
            clock.Now=new DateTimeOffset(first,TimeSpan.Zero).AddMinutes(60).AddTicks(1);page=await client.GetStringAsync(path);
            check(!page.Contains("name=\"revision\"")&&WebUtility.HtmlDecode(page).Contains("Đã quá 60 phút"),"HTTP expired form hidden and clear notice");
            var freshToken=await client.GetStringAsync("/fixture-csrf");bad=new(payload){["method"]="0",["revision"]="1",["requestKey"]=Guid.NewGuid().ToString(),["__RequestVerificationToken"]=freshToken};
            check((await Post(bad)).StatusCode==HttpStatusCode.Conflict,"HTTP stale page cannot bypass expiry");
            clock.Now=DateTimeOffset.UtcNow;
        }
        finally{await app.StopAsync();}
    }
    private sealed class Auth(IOptionsMonitor<AuthenticationSchemeOptions> o,ILoggerFactory l,UrlEncoder e):AuthenticationHandler<AuthenticationSchemeOptions>(o,l,e)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var id=Request.Headers["X-Fixture-User"].ToString();if(id is not("11" or "14" or "15" or "16" or "20"))return Task.FromResult(AuthenticateResult.NoResult());
            var role=id=="11"?"Admin":id=="20"?"Customer":"Staff";
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,role)],Scheme.Name)),Scheme.Name)));
        }
    }
}
