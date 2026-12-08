using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

internal static class VnpayHttpChecks
{
    public static async Task<int> RunAsync(DbContextOptions<KDContext> dbOptions,VnpayOptions options,IVnpayGateway gateway,Dictionary<string,string[]> signed)
    {
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{ApplicationName=typeof(VnpayController).Assembly.GetName().Name,EnvironmentName="VnpayOfflineFixture",ContentRootPath=Directory.GetCurrentDirectory()});
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");builder.Services.AddLogging();
        builder.Services.AddScoped<KDContext>(_=>new KDContext(dbOptions));builder.Services.AddSingleton<IOptions<VnpayOptions>>(Options.Create(options));
        builder.Services.AddSingleton<IOptions<PaymentLedgerOptions>>(Options.Create(new PaymentLedgerOptions{Enabled=true}));builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddSingleton(gateway);builder.Services.AddScoped<IMembershipService,MembershipService>();builder.Services.AddSingleton<IMomoPaymentService,NoNetworkMomo>();
        builder.Services.AddScoped<MomoSettlementService>();builder.Services.AddScoped<VnpayPaymentService>();builder.Services.AddScoped<AccessControl>();builder.Services.AddHttpContextAccessor();
        builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions,Auth>("Fixture",_=>{});builder.Services.AddAuthorization();
        builder.Services.AddScoped<CustomerPresentationService>();builder.Services.AddDistributedMemoryCache();builder.Services.AddSession();
        builder.Services.AddLocalization(o=>o.ResourcesPath="Resources");builder.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();
        builder.Services.AddControllersWithViews(o=>o.Filters.Add<KD_Restaurant.Localization.CustomerPresentationFilter>()).AddViewLocalization().AddApplicationPart(typeof(VnpayController).Assembly);
        await using var app=builder.Build();app.UseRouting();app.UseMiddleware<KD_Restaurant.Localization.CustomerUiCultureMiddleware>();app.UseSession();app.UseAuthentication();app.UseAuthorization();
        app.MapGet("/fixture-csrf",(HttpContext h,IAntiforgery a)=>a.GetAndStoreTokens(h).RequestToken);
        app.MapControllerRoute("default","{controller=Home}/{action=Index}/{id?}");await app.StartAsync();
        var count=0;void Check(bool yes,string label){if(!yes)throw new Exception("HTTP VNPAY: "+label);count++;Console.WriteLine("PASS: HTTP "+label);}
        try
        {
            using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
            var page=await client.GetAsync("/Vnpay?orderId=1");Check(page.StatusCode==HttpStatusCode.Unauthorized,"anonymous customer page denied");
            client.DefaultRequestHeaders.Add("X-Fixture-User","2");Check((await client.GetAsync("/Vnpay?orderId=1")).StatusCode==HttpStatusCode.Forbidden,"Staff online flow denied");
            client.DefaultRequestHeaders.Remove("X-Fixture-User");client.DefaultRequestHeaders.Add("X-Fixture-User","1");
            page=await client.GetAsync("/Vnpay?orderId=1");var html=await page.Content.ReadAsStringAsync();
            Check(page.StatusCode==HttpStatusCode.OK&&WebUtility.HtmlDecode(html).Contains("VNPAY Sandbox"),"customer Razor renders Sandbox payment page");
            var checkoutPage=await client.GetAsync("/Cart/BookingCheckout?id=1");
            var checkoutHtml=WebUtility.HtmlDecode(await checkoutPage.Content.ReadAsStringAsync());
            Check(checkoutPage.StatusCode==HttpStatusCode.OK&&checkoutHtml.Contains("data-booking-checkout")&&checkoutHtml.Contains("ConfirmPayment"),"BookingCheckout existing Order renders original form and payment action");
            Check(!System.Text.RegularExpressions.Regex.IsMatch(checkoutHtml,"""<input[^>]*name="paymentMethod"[^>]*\bchecked\b"""),"Checkout does not choose a payment method automatically");
            Check(html.Contains("name=\"requestKey\"")&&html.Contains("__RequestVerificationToken")&&!html.Contains("name=\"amount\""),"request key/CSRF and no editable financial amount");
            Check((await client.GetAsync("/Vnpay?orderId=999")).StatusCode==HttpStatusCode.NotFound,"unknown Order not revealed");
            Check((await client.PostAsync("/Vnpay/Start",new FormUrlEncodedContent(new Dictionary<string,string>{{"orderId","1"},{"requestKey",Guid.NewGuid().ToString()}}))).StatusCode==HttpStatusCode.BadRequest,"Start POST requires antiforgery");
            Check((await client.GetAsync("/Vnpay/Start?orderId=1")).StatusCode==HttpStatusCode.MethodNotAllowed,"Start cannot mutate by GET");
            var token=await client.GetStringAsync("/fixture-csrf");
            Check((await client.PostAsync("/Vnpay/Start",new FormUrlEncodedContent(new Dictionary<string,string>{{"orderId","999"},{"requestKey",Guid.NewGuid().ToString()},{"__RequestVerificationToken",token}}))).StatusCode==HttpStatusCode.NotFound,"forged POST owner checked before write transaction");
            var invalid=await client.GetStringAsync("/Vnpay/Ipn?vnp_TxnRef=forged");Check(invalid.Contains("97"),"anonymous IPN rejects invalid signature");
            var query=string.Join("&",signed.SelectMany(p=>p.Value.Select(value=>WebUtility.UrlEncode(p.Key)+"="+WebUtility.UrlEncode(value))));
            var unknown=await client.GetStringAsync("/Vnpay/Ipn?"+query);Check(unknown.Contains("01"),"signed unknown transaction is not credited via IPN HTTP");
            var returned=await client.GetStringAsync("/Vnpay/Return?"+query);Check(returned.Contains("data-result=\"pending\"")&&!returned.Contains("data-result=\"success\""),"valid Return still displays no Paid assertion");
            await using(var db=new KDContext(dbOptions))Check(!await db.OrderPayments.AnyAsync()&&!await db.tblPointHistory.AnyAsync(),"Return/unknown IPN created no receipt or points");
            options.Enabled=false;Check((await client.GetAsync("/Vnpay?orderId=1")).StatusCode==HttpStatusCode.NotFound,"disabled feature returns 404");options.Enabled=true;
        }
        finally{await app.StopAsync();}
        return count;
    }
    private sealed class Auth(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var id=Request.Headers["X-Fixture-User"].ToString();if(id is not("1" or "2"))return Task.FromResult(AuthenticateResult.NoResult());
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,id=="1"?"Customer":"Staff")],Scheme.Name)),Scheme.Name)));
        }
    }
}
