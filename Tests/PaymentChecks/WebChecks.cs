using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Identity;

// Hosts actual controllers and compiled Razor views, but NEVER invokes application Program/DbSeeder.
// The only outbound HttpClient allowed here is the loopback test client; MoMo uses a fake handler.
internal static class WebChecks
{
    public static async Task RunAsync(bool serve)
    {
        await using var fixture = await Fixture.Create();
        fixture.Db.tblRole.Add(new tblRole { IdRole = 2, RoleName = RoleNames.Admin });
        fixture.Db.tblUser.Add(new tblUser { IdUser = 3, IdRole = 2, UserName = "test-admin", Password = "test-only", IsActive = true });
        fixture.Db.tblRolePermission.Add(new tblRolePermission { IdRole = 2, PermissionKey = PermissionKeys.OrderManagement, IsAllowed = true });
        await fixture.Db.SaveChangesAsync();

        var contentRoot = Path.GetFullPath("Tests/PaymentChecks/.artifacts/web-root");
        Directory.CreateDirectory(contentRoot);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(CartController).Assembly.GetName().Name,
            ContentRootPath = contentRoot, WebRootPath = Path.GetFullPath("wwwroot"), Args = Array.Empty<string>()
        });
        builder.Configuration.Sources.Clear(); // Do not use runtime credentials or connection strings.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BookingTableAssignment:AllowedBranchesByUser:3:0"] = "1",
            ["BookingOrderRead:AllowedBranchesByUser:3:0"] = "1",
            ["BookingOrderRead:AllowedBranchesByUser:93:0"] = "1",
            ["BookingOrderRead:AllowedBranchesByUser:381:0"] = "1",
            ["BookingOrderRead:AllowedBranchesByUser:382:0"] = "1",
            ["BookingOrderCreation:AllowedBranchesByUser:382:0"] = "1",
            ["OrderSettlement:AllowedBranchesByUser:383:0"] = "1",
            ["BookingTableAssignment:AllowedBranchesByUser:93:0"] = "1",
            ["BookingCancellation:AllowedBranchesByUser:3:0"] = "1",
            ["BookingCancellation:AllowedBranchesByUser:93:0"] = "1",
            ["OrderSettlement:AllowedBranchesByUser:3:0"] = "1",
            ["OrderSettlement:AllowedBranchesByUser:93:0"] = "1",
            ["BookingFinish:AllowedBranchesByUser:3:0"] = "1",
            ["BookingFinish:AllowedBranchesByUser:93:0"] = "1",
            ["OrderVoid:AllowedBranchesByUser:3:0"] = "1",
            ["OrderVoid:AllowedBranchesByUser:93:0"] = "1",
            ["BookingOrderCreation:AllowedBranchesByUser:3:0"] = "1",
            ["BookingOrderCreation:AllowedBranchesByUser:93:0"] = "1",
            ["BookingWalkIn:AllowedBranchesByUser:3:0"] = "1"
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddDbContext<KDContext>(o => o.UseSqlite(fixture.Connection.ConnectionString));
        builder.Services.AddDistributedMemoryCache();
        builder.Services.AddSession();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        { o.LoginPath = "/Account/Login"; o.AccessDeniedPath = "/Account/AccessDenied"; });
        builder.Services.AddAuthorization();
        builder.Services.AddControllersWithViews().AddApplicationPart(typeof(CartController).Assembly);
        builder.Services.AddScoped<IMembershipService, MembershipService>();
        builder.Services.AddScoped<IPasswordHasher<tblUser>, PasswordHasher<tblUser>>();
        builder.Services.AddScoped<IMomoPaymentService>(_ => Fixture.Gateway(new StubNetwork(async request =>
        {
            if (request.RequestUri?.AbsolutePath != "/v2/gateway/api/query")
                throw new InvalidOperationException("Only a mocked query is allowed in HTTP checks.");
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            return Fixture.QueryResponse(new
            {
                partnerCode = "test-partner", requestId = json.RootElement.GetProperty("requestId").GetString(),
                orderId = "payment-1", amount = 100000, transId = 0, resultCode = 1005,
                responseTime = 1700000000000L, extraData = ""
            });
        })));
        builder.Services.AddScoped<MomoSettlementService>();
        builder.Services.AddScoped<IBookingNotificationService, NoNotifications>();
        await using var app = builder.Build();
        // Diagnostics for this fake-data host only; preserve the original exception/HTTP failure.
        app.Use(async (context, next) =>
        {
            try { await next(context); }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"ISOLATED HTTP EXCEPTION {ex.GetType().Name}: {ex.Message}");
                throw;
            }
        });
        app.UseStaticFiles();
        app.UseRouting(); app.UseSession(); app.UseAuthentication(); app.UseAuthorization();

        // Routes exist only in this disposable loopback-only test host.
        app.MapGet("/__checks/guest-order", (HttpContext http) =>
        {
            OrderAccess.GrantCreatedOrder(http.Session, 1);
            return Results.Redirect("/Cart/Checkout/1");
        });
        // BO-01 fixture access: these routes are never compiled into production startup.
        app.MapPost("/__checks/money-cart", async (HttpContext http) =>
        {
            http.Session.SetString("Cart", await new StreamReader(http.Request.Body).ReadToEndAsync());
            return Results.NoContent();
        });
        app.MapGet("/__checks/money-cart", (HttpContext http) => Results.Text(http.Session.GetString("Cart") ?? ""));
        app.MapGet("/__checks/login/{id:int}", async (int id, HttpContext http, KDContext db) =>
        {
            var user = await db.tblUser.Include(u => u.Role).SingleAsync(u => u.IdUser == id);
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
                new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, id.ToString(CultureInfo.InvariantCulture)),
                    new Claim(ClaimTypes.Name, user.UserName), new Claim(ClaimTypes.Role, user.Role!.RoleName)
                }, CookieAuthenticationDefaults.AuthenticationScheme)));
            return Results.Redirect(id == 3 ? "/Admin/MomoPayments" : "/Cart/Checkout/1");
        });
        app.MapControllerRoute("areas", "{area:exists}/{controller=Home}/{action=Index}/{id?}");
        app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
        await app.StartAsync();
        var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        if (serve)
        {
            Console.WriteLine($"Isolated UI host: {url}");
            Console.WriteLine("Only fake SQLite data; auto-stop after 3 minutes.");
            await Task.Delay(TimeSpan.FromMinutes(3));
            await app.StopAsync();
            return;
        }

        var count = 0;
        void Expect(bool ok, string name)
        {
            if (!ok) throw new Exception($"HTTP check failed: {name}");
            Console.WriteLine($"HTTP PASS {++count}: {name}");
        }
        HttpClient Client() => new(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false })
        { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(30) };
        async Task<string> Token(HttpClient client, string path)
        {
            using var response = await client.GetAsync(path);
            var html = await response.Content.ReadAsStringAsync();
            Expect(response.StatusCode == HttpStatusCode.OK, $"Razor GET {path}");
            var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
            if (!match.Success) throw new Exception("Rendered form does not contain an antiforgery token.");
            return WebUtility.HtmlDecode(match.Groups[1].Value);
        }
        using var guest = Client(); using var outsider = Client(); using var customer = Client(); using var admin = Client();
        Expect((await outsider.GetAsync("/Cart/Checkout/1")).StatusCode == HttpStatusCode.NotFound,
            "guest without creation session cannot view another order");
        await guest.GetAsync("/__checks/guest-order");
        var token = await Token(guest, "/Cart/Checkout/1");
        Expect((await guest.PostAsync("/Cart/ConfirmPayment", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["id"] = "1", ["paymentMethod"] = "BANK_TRANSFER" }))).StatusCode == HttpStatusCode.BadRequest,
            "MVC rejects payment POST without antiforgery token");
        Expect((await guest.PostAsync("/Cart/ConfirmPayment", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["id"] = "999", ["paymentMethod"] = "BANK_TRANSFER", ["__RequestVerificationToken"] = token }))).StatusCode == HttpStatusCode.NotFound,
            "valid antiforgery token does not authorize another order ID");
        Expect((await outsider.GetAsync("/Admin/MomoPayments")).StatusCode == HttpStatusCode.Redirect,
            "anonymous admin request receives cookie challenge");
        await customer.GetAsync("/__checks/login/1");
        Expect((await customer.GetAsync("/Admin/MomoPayments")).StatusCode == HttpStatusCode.Redirect,
            "Customer role cannot open reconciliation admin page");
        await admin.GetAsync("/__checks/login/3");
        var adminToken = await Token(admin, "/Admin/MomoPayments");
        var paymentId = (await fixture.Db.tblMomoPayment.AsNoTracking().SingleAsync()).Id;
        Expect((await admin.PostAsync("/Admin/MomoPayments/Reconcile", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["id"] = paymentId.ToString() }))).StatusCode == HttpStatusCode.BadRequest,
            "admin reconciliation POST requires antiforgery token");
        Expect((await admin.PostAsync("/Admin/MomoPayments/Reconcile", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["id"] = paymentId.ToString(), ["__RequestVerificationToken"] = adminToken }))).StatusCode == HttpStatusCode.Redirect,
            "authorized admin can reconcile through a real form POST using fake gateway");
        fixture.Db.ChangeTracker.Clear();
        Expect((await fixture.Db.tblMomoPayment.SingleAsync()).State == MomoPaymentState.Failed,
            "mock final failure persists without marking order paid");
        Expect((await guest.PostAsync("/Cart/MomoNotify", new StringContent("{}", System.Text.Encoding.UTF8, "application/json")))
            .StatusCode == HttpStatusCode.BadRequest, "anonymous IPN with missing signature is rejected");
        Expect((await fixture.Db.tblOrder.SingleAsync()).PaymentTime == null, "invalid requests did not settle order");
        Console.WriteLine($"Completed {count} real HTTP/MVC checks against isolated SQLite.");
        await LogoutWebChecks.RunAsync(url, fixture);
        await CurrentOrderChecks.RunHttpAsync(url, fixture);
        await MenuItemChecks.RunHttpAsync(url, fixture);
        await MenuChecks.RunHttpAsync(url, fixture);
        await SliderChecks.RunHttpAsync(url, fixture);
        await MoneyChecks.RunHttpAsync(url, fixture);
        await OrderStateChecks.RunHttpAsync(url, fixture);
        await MoneyConsistencyChecks.RunHttpAsync(url, fixture);
        await OrderIdentityChecks.RunHttpAsync(url, fixture);
        await OrderReadinessChecks.RunHttpAsync(url, fixture);
        await AssignTableChecks.RunHttpAsync(url, fixture);
        await BookingCancellationChecks.RunHttpAsync(url, fixture);
        await OrderVoidChecks.RunHttpAsync(url, fixture);
        await MomoReturnCartChecks.RunHttpAsync(url, fixture);
        await BookingSettlementChecks.RunHttpAsync(url, fixture);
        await AdditionalOrderChecks.RunHttpAsync(url, fixture);
        await BookingIntegrationChecks.RunAsync(url, fixture);
        await BranchReadChecks.RunAsync(url, fixture);
        await app.StopAsync();
    }
}
