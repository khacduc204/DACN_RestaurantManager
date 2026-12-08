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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

internal static class LedgerHttpChecks
{
    public static async Task<int> RunAsync(DbContextOptions<KDContext> options,IConfiguration config,IOptions<PaymentLedgerOptions> flag,TimeProvider clock,Func<Task<int>> seed)
    {
        var b=WebApplication.CreateBuilder(new WebApplicationOptions{ApplicationName=typeof(PaymentLedgerController).Assembly.GetName().Name,EnvironmentName="LedgerFixture",ContentRootPath=Directory.GetCurrentDirectory()});
        b.Logging.ClearProviders();b.Configuration.Sources.Clear();b.Configuration.AddConfiguration(config);b.WebHost.UseUrls("http://127.0.0.1:0");
        b.Services.AddScoped<KDContext>(_=>new LedgerFixture(options));b.Services.AddSingleton(flag);b.Services.AddSingleton(clock);
        b.Services.AddScoped<AccessControl>();b.Services.AddHttpContextAccessor();b.Services.AddScoped<IMembershipService,MembershipService>();b.Services.AddSingleton<IMomoPaymentService,NoNetworkMomo>();
        b.Services.AddScoped<MomoSettlementService>();b.Services.AddScoped<OrderPaymentService>();b.Services.AddAuthorization();b.Services.AddScoped<IAuthorizationHandler,PermissionHandler>();
        b.Services.AddSingleton<IBookingNotificationService,NoNotifications>();
        b.Services.AddSingleton<IOptions<VnpayOptions>>(Options.Create(new VnpayOptions()));
        b.Services.AddSingleton<IVnpayGateway,VnpayProtocol>();b.Services.AddScoped<VnpayPaymentService>();
        b.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions,Auth>("Fixture",_=>{});
        b.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(PaymentLedgerController).Assembly);
        await using var app=b.Build();app.UseRouting();app.UseAuthentication();app.UseAuthorization();
        app.MapGet("/fixture-csrf",(HttpContext h,IAntiforgery a)=>a.GetAndStoreTokens(h).RequestToken);
        app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");
        await app.StartAsync();var count=0;void Check(bool ok,string label){if(!ok)throw new Exception("HTTP "+label);count++;Console.WriteLine("PASS: HTTP "+label);}
        try
        {
            var url=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(url)};
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            var id=await seed();
            Dictionary<string,string> Form(string token="")=>new(){["orderId"]=id.ToString(),["method"]="0",["amount"]="200000",["receivedVerified"]="true",["requestKey"]=Guid.NewGuid().ToString(),["__RequestVerificationToken"]=token};
            Check((await client.PostAsync("/Admin/PaymentLedger/Confirm",new FormUrlEncodedContent(Form()))).StatusCode==HttpStatusCode.Unauthorized,"anonymous cannot collect");
            client.DefaultRequestHeaders.Add("X-Fixture-User","11");
            Check((await client.PostAsync("/Admin/PaymentLedger/Confirm",new FormUrlEncodedContent(Form()))).StatusCode==HttpStatusCode.BadRequest,"missing AntiForgery rejected");
            Check((await client.GetAsync("/Admin/PaymentLedger/Confirm?orderId="+id)).StatusCode==HttpStatusCode.MethodNotAllowed,"GET cannot mutate");
            var token=await client.GetStringAsync("/fixture-csrf");var form=Form(token);
            int bookingId;
            await using(var db=new LedgerFixture(options))bookingId=(await db.tblOrder.FindAsync(id))!.IdBooking!.Value;
            var legacy=new Dictionary<string,string>{["BookingId"]=bookingId.ToString(),["OrderId"]=id.ToString(),["PaymentMethod"]="Tiền mặt",["AmountGiven"]="500000",["__RequestVerificationToken"]=token};
            foreach(var action in new[]{"SettleOrder","CompleteOrder"})
                Check((await client.PostAsync("/Admin/Bookings/"+action,new FormUrlEncodedContent(legacy))).StatusCode==HttpStatusCode.Conflict,"legacy "+action+" cannot bypass Ledger before first receipt");
            await using(var db=new LedgerFixture(options))Check(!await db.OrderPayments.AnyAsync(p=>p.IdOrder==id)&&!(await db.tblOrder.FindAsync(id))!.PaymentTime.HasValue,"rejected legacy POST creates no receipt or Paid marker");
            form["receivedVerified"]="false";Check((await client.PostAsync("/Admin/PaymentLedger/Confirm",new FormUrlEncodedContent(form))).StatusCode==HttpStatusCode.Conflict,"unverified cash is not confirmed merely by row creation");
            form["receivedVerified"]="true";Check((await client.PostAsync("/Admin/PaymentLedger/Confirm",new FormUrlEncodedContent(form))).StatusCode==HttpStatusCode.OK,"staff HTTP confirms received cash");
            Check((await client.PostAsync("/Admin/PaymentLedger/Confirm",new FormUrlEncodedContent(form))).StatusCode==HttpStatusCode.OK,"HTTP replay idempotent");
            Check((await client.PostAsync("/Admin/Bookings/SettleOrder",new FormUrlEncodedContent(legacy))).StatusCode==HttpStatusCode.Conflict,"legacy POST cannot bypass partially collected Ledger");
            await using(var db=new LedgerFixture(options))Check(await db.OrderPayments.CountAsync(p=>p.IdOrder==id)==1&&!(await db.tblOrder.FindAsync(id))!.PaymentTime.HasValue,"fresh SQL HTTP partial/replay persists one payment, not Paid");
            Check((await client.GetAsync("/Admin/PaymentLedger?orderId="+id)).StatusCode==HttpStatusCode.OK,"scoped read summary endpoint");
            client.DefaultRequestHeaders.Remove("X-Fixture-User");client.DefaultRequestHeaders.Add("X-Fixture-User","20");token=await client.GetStringAsync("/fixture-csrf");
            Check((await client.PostAsync("/Admin/PaymentLedger/Confirm",new FormUrlEncodedContent(Form(token)))).StatusCode==HttpStatusCode.Forbidden,"Customer cannot confirm manual transfer/cash");
            client.DefaultRequestHeaders.Remove("X-Fixture-User");client.DefaultRequestHeaders.Add("X-Fixture-User","15");token=await client.GetStringAsync("/fixture-csrf");
            Check((await client.PostAsync("/Admin/PaymentLedger/Confirm",new FormUrlEncodedContent(Form(token)))).StatusCode==HttpStatusCode.Forbidden,"cross branch POST denied server-side");
            client.DefaultRequestHeaders.Remove("X-Fixture-User");client.DefaultRequestHeaders.Add("X-Fixture-User","14");token=await client.GetStringAsync("/fixture-csrf");
            await using(var db=new LedgerFixture(options)){var branch=await db.tblUserBranch.SingleAsync(a=>a.IdUser==14);branch.IsActive=false;await db.SaveChangesAsync();}
            Check((await client.PostAsync("/Admin/PaymentLedger/Confirm",new FormUrlEncodedContent(Form(token)))).StatusCode==HttpStatusCode.Forbidden,"revoked branch rejects old fixture principal");
        }
        finally{await app.StopAsync();}
        return count;
    }
    private sealed class NoNotifications:IBookingNotificationService
    {
        public Task SendTableAssignmentEmailAsync(tblBooking b,tblTable t,CancellationToken ct=default)=>throw new Exception("Email forbidden");
        public Task SendBookingCancelledEmailAsync(tblBooking b,string? reason,CancellationToken ct=default)=>throw new Exception("Email forbidden");
    }
    private sealed class Auth(IOptionsMonitor<AuthenticationSchemeOptions> o,ILoggerFactory l,UrlEncoder e):AuthenticationHandler<AuthenticationSchemeOptions>(o,l,e)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var id=Request.Headers["X-Fixture-User"].ToString();if(id is not("11" or "14" or "15" or "20"))return Task.FromResult(AuthenticateResult.NoResult());
            var role=id=="11"?"Admin":id=="20"?"Customer":"Staff";
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,role)],Scheme.Name)),Scheme.Name)));
        }
    }
}
