using System.Diagnostics;
using System.Security.Claims;
using System.Text.Encodings.Web;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

internal static class BookingBrowserFixture
{
    public static async Task RunAsync()
    {
        var options = new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("BookingBrowser-"+Guid.NewGuid())
            .ReplaceService<IDbContextTransactionManager,MemoryTransactions>().Options;
        await using(var db=new MemoryDb(options))
        {
            db.AddRange(new tblRole {IdRole=1,RoleName="Admin"},new tblUser {IdUser=1,IdRole=1,UserName="browser-fixture",Password="fixture-only",IsActive=true},
                new tblCustomer {IdCustomer=1,IdUser=1,FullName="Khách kiểm thử cô lập",PhoneNumber="0000000000",IsActive=true},
                new tblBranch {IdBranch=1,BranchName="Chi nhánh kiểm thử cô lập",IsActive=true},
                new tblBooking_status {IdStatus=1,StatusName="Chưa nhận bàn",isActive=true},new tblBooking_status {IdStatus=2,StatusName="Đã nhận bàn",isActive=true},
                new tblBooking_status {IdStatus=3,StatusName="Đã hủy",isActive=true},new tblBooking_status {IdStatus=4,StatusName="Đã hoàn thành",isActive=true},
                new tblMenuCategory {IdCategory=1,Title="Fixture",IsActive=true},new tblMenuItem {IdMenuItem=1,IdCategory=1,Title="Món ăn kiểm thử snapshot",Price=100000,PriceSale=0,IsActive=true});
            var day=BookingSchedule.VietnamNow.Date;
            db.AddRange(new tblBooking {IdBooking=1,IdCustomer=1,IdBranch=1,BookingDate=day.AddDays(-1),TimeSlot="18:30",NumberGuests=4,IdStatus=1,isActive=true},
                new tblBooking {IdBooking=2,IdCustomer=1,IdBranch=1,BookingDate=day,TimeSlot="18:30",NumberGuests=2,IdStatus=2,isActive=true,ServiceStartedAtUtc=DateTime.UtcNow},
                new tblBooking {IdBooking=3,IdCustomer=1,IdBranch=1,BookingDate=day,TimeSlot="19:00",NumberGuests=3,IdStatus=2,isActive=true});
            db.AddRange(new tblOrder {IdOrder=100,IdBooking=3,IdCustomer=1,OrderDate=BookingSchedule.VietnamNow,Status=1,PaymentMethod="Tiền mặt",PaymentTime=BookingSchedule.VietnamNow,TotalCost=100000,TotalAmount=100000,OriginalAmount=100000},
                new tblOrder {IdOrder=101,IdBooking=3,IdCustomer=1,OrderDate=BookingSchedule.VietnamNow,Status=1,PaymentMethod="Chưa xác định",TotalAmount=100000,OriginalAmount=100000});
            db.AddRange(new tblOrder_detail {Id=100,IdOrder=100,IdMenuItem=1,Quantity=1,PriceSale=100000,OriginalPrice=100000,Amount=100000},
                new tblOrder_detail {Id=101,IdOrder=101,IdMenuItem=1,Quantity=1,PriceSale=100000,OriginalPrice=100000,Amount=100000});
            foreach(var permission in PermissionKeys.All) db.Add(new tblRolePermission {IdRole=1,PermissionKey=permission,IsAllowed=true});
            db.Add(new tblPromotion {IdPromotion=1,Code="BROWSER10",Name="Khuyến mãi kiểm thử cô lập",DiscountType=PromotionDiscountType.Percentage,PercentValue=10,MaxTotalUses=10,ApplyToAllBranches=true,IsActive=true,StartAtUtc=DateTime.UtcNow.AddDays(-1),EndAtUtc=DateTime.UtcNow.AddDays(1),CreatedAtUtc=DateTime.UtcNow});
            await db.SaveChangesAsync();
        }
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions {ApplicationName=typeof(CartController).Assembly.FullName,
            ContentRootPath=Directory.GetCurrentDirectory(),WebRootPath=Path.Combine(Directory.GetCurrentDirectory(),"wwwroot"),EnvironmentName="Demo"});
        builder.Configuration.Sources.Clear();builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?> { ["Security:SuperAdminUserIds:0"]="1",["PaymentDemo:Enabled"]="true",["PaymentDemo:IsolatedFixture"]="true",["PaymentDemo:Outcome"]="Pending" });
        builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddHttpContextAccessor();builder.Services.AddScoped<AccessControl>();
        builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler,PermissionHandler>();
        builder.Services.AddScoped<KDContext>(_=>new MemoryDb(options));builder.Services.AddScoped<IMembershipService,MembershipService>();
        builder.Services.AddSingleton<IMomoPaymentService,LocalGateway>();builder.Services.AddSingleton<IBookingNotificationService,SilentNotifications>();
        builder.Services.AddScoped<MomoSettlementService>();builder.Services.AddScoped<OrderPromotionService>();builder.Services.AddScoped<PromotionCatalogService>();
        builder.Services.AddSingleton(TimeProvider.System);builder.Services.AddScoped<PaymentDemoGate>();builder.Services.AddScoped<TenderPaymentService>();
        builder.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(CartController).Assembly).AddRazorRuntimeCompilation();
        builder.Services.AddDistributedMemoryCache();builder.Services.AddSession();
        builder.Services.AddAuthentication("BrowserFixture").AddScheme<AuthenticationSchemeOptions,BrowserFixtureAuthentication>("BrowserFixture",_=>{});builder.Services.AddAuthorization();
        await using var app=builder.Build();
        app.Use(async(context,next)=> { if(context.Request.Method!="GET" && context.Request.Method!="HEAD") { context.Response.StatusCode=405;return; } await next(); });
        app.UseStaticFiles();app.UseSession();app.UseRouting();app.UseAuthentication();app.UseAuthorization();
        app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");app.MapControllerRoute("default","{controller=Home}/{action=Index}/{id?}");
        await app.StartAsync();
        var address=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        try
        {
            // Compile and exercise the actual .cshtml before navigating Chrome; do not
            // confuse the first runtime compilation with a browser rendering timeout.
            using var warmup = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(120) };
            var response = await warmup.GetAsync("/Admin/Bookings/CurrentOrder?bookingId=3&orderId=101");
            if (!response.IsSuccessStatusCode) throw new Exception("Runtime Razor CurrentOrder warmup failed: " + (int)response.StatusCode + " " + (await response.Content.ReadAsStringAsync())[..Math.Min(2000,(int)response.Content.Headers.ContentLength.GetValueOrDefault(0))]);
            Console.WriteLine("PASS: CurrentOrder HTTP 200 with Razor runtime compilation (fixture only).");
            var start=new ProcessStartInfo("node") {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            start.ArgumentList.Add("Tests/BookingRefactorChecks/browser-checks.cjs");start.ArgumentList.Add(address);
            using var process=Process.Start(start) ?? throw new Exception("Unable to start owned browser fixture runner");
            var output=process.StandardOutput.ReadToEndAsync();var error=process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();Console.Write(await output);Console.Error.Write(await error);
            if(process.ExitCode!=0) throw new Exception("Browser fixture assertions failed");
        }
        finally { await app.StopAsync(); }
    }
}

internal sealed class BrowserFixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.Success(
        new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,"1"),new Claim(ClaimTypes.Role,"Admin"),
            new Claim(ClaimTypes.Name,"Isolated browser fixture")},Scheme.Name)),Scheme.Name)));
}
