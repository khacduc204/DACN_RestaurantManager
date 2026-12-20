using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using KD_Restaurant.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// Integration-only provider. No SQL connections, schema creation, migrations, Seeder or real gateway.
// InMemory cannot test SQL locking/rollback; the lease only supplies the transaction contract to domain code.
internal sealed class MemoryTransactions : IDbContextTransactionManager
{
    public IDbContextTransaction? CurrentTransaction { get; private set; }
    public IDbContextTransaction BeginTransaction() => CurrentTransaction = new Lease(this);
    public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken token = default) => Task.FromResult(BeginTransaction());
    public void CommitTransaction() => CurrentTransaction?.Commit();
    public Task CommitTransactionAsync(CancellationToken token = default) { CommitTransaction(); return Task.CompletedTask; }
    public void RollbackTransaction() => CurrentTransaction?.Rollback();
    public Task RollbackTransactionAsync(CancellationToken token = default) { RollbackTransaction(); return Task.CompletedTask; }
    public void ResetState() => CurrentTransaction = null;
    public Task ResetStateAsync(CancellationToken token = default) { ResetState(); return Task.CompletedTask; }
    private sealed class Lease(MemoryTransactions owner) : IDbContextTransaction
    {
        public Guid TransactionId { get; } = Guid.NewGuid();
        public void Commit() => owner.ResetState();
        public void Rollback() => owner.ResetState();
        public void Dispose() => owner.ResetState();
        public Task CommitAsync(CancellationToken token = default) { Commit(); return Task.CompletedTask; }
        public Task RollbackAsync(CancellationToken token = default) { Rollback(); return Task.CompletedTask; }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}

internal sealed class MemoryDb(DbContextOptions<KDContext> options) : KDContext(options)
{
    private static long version;
    public override Task<int> SaveChangesAsync(CancellationToken token = default)
    {
        foreach (var e in ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList())
        {
            var bytes = BitConverter.GetBytes(Interlocked.Increment(ref version));
            if (e.Entity is tblPromotion p) p.RowVersion = bytes;
            if (e.Entity is tblOrderPromotion op) op.RowVersion = bytes;
        }
        return base.SaveChangesAsync(token);
    }
}

internal sealed class LocalGateway : IMomoPaymentService
{
    public MomoPaymentRequest? LastRequest { get; private set; }
    public string PartnerCode => "OFFLINE";
    public bool ValidateCallback(MomoCallbackModel c) => c.Signature == "offline-valid";
    public string? ConfigurationError() => null;
    public Task<MomoQueryResult?> QueryPaymentAsync(string id, CancellationToken token = default) => Task.FromResult<MomoQueryResult?>(null);
    public Task<MomoPaymentResult> CreatePaymentAsync(MomoPaymentRequest p, CancellationToken token = default)
    { LastRequest = p; return Task.FromResult(new MomoPaymentResult(true, "https://gateway.invalid/pay", null)); }
}
internal sealed class SilentNotifications : IBookingNotificationService
{
    public Task SendTableAssignmentEmailAsync(tblBooking b, tblTable t, CancellationToken token = default) => Task.CompletedTask;
    public Task SendBookingCancelledEmailAsync(tblBooking b, string? reason, CancellationToken token = default) => Task.CompletedTask;
}
internal sealed class HeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var role = Request.Headers["X-Test-Role"].ToString();
        if (role.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());
        var fixtureUser = int.TryParse(Request.Headers["X-Test-User"], out var suppliedUser) && suppliedUser > 0 ? suppliedUser : 1;
        var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, fixtureUser.ToString()), new Claim(ClaimTypes.Name, "Offline admin"), new Claim(ClaimTypes.Role, role) }, Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}

internal static class PromotionIntegrationChecks
{
    private static int checks;
    private static void Check(bool value, string message) { if (!value) throw new Exception("Integration: " + message); checks++; }
    private static async Task Reject(Func<Task> action, string label)
    {
        try { await action(); } catch (Exception e) when (e is OrderValueException or System.ComponentModel.DataAnnotations.ValidationException) { checks++; return; }
        throw new Exception("Expected rejection: " + label);
    }
    private static DbContextOptions<KDContext> Options() => new DbContextOptionsBuilder<KDContext>()
        .UseInMemoryDatabase("Promotion-" + Guid.NewGuid()).ReplaceService<IDbContextTransactionManager, MemoryTransactions>().Options;
    private static async Task Fixtures(KDContext db)
    {
        db.AddRange(new tblBranch { IdBranch = 1, BranchName = "Demo", IsActive = true }, new tblBranch { IdBranch = 2, BranchName = "Other", IsActive = true },
            new tblRole { IdRole = 1, RoleName = "Admin" }, new tblUser { IdUser = 1, IdRole = 1, UserName = "offline", Password = "offline", IsActive = true },
            new tblCustomer { IdCustomer = 1, IdUser = 1, FullName = "Offline member", IsActive = true },
            new tblMenuCategory { IdCategory = 1, Title = "Menu", IsActive = true },
            new tblMenuItem { IdMenuItem = 1, IdCategory = 1, Title = "Dish", Price = 500000, PriceSale = 0, PriceCost = 100000, IsActive = true },
            new tblBooking_status { IdStatus = 1, StatusName = "Chờ xác nhận", isActive = true }, new tblBooking_status { IdStatus = 2, StatusName = "Đang phục vụ", isActive = true },
            new tblBooking_status { IdStatus = 4, StatusName = "Hoàn tất", isActive = true },
            new tblTable_status { IdStatus = 1, StatusName = "Bàn trống", isActive = true }, new tblTable_status { IdStatus = 2, StatusName = "Đang phục vụ", isActive = true },
            new tblTable_status { IdStatus = 3, StatusName = "Đã đặt trước", isActive = true },
            new tblArea { IdArea = 1, IdBranch = 1, AreaName = "Hall", isActive = true },
            new tblTable { IdTable = 1, IdArea = 1, IdStatus = 1, TableName = "A1", isActive = true });
        db.Add(new tblUserBranch { IdUser = 1, IdBranch = 1 });
        foreach (var key in PermissionKeys.All) db.Add(new tblRolePermission { IdRole = 1, PermissionKey = key, IsAllowed = true });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
    }
    private static PromotionFormModel Form(string code = " promo10 ") => new() { Code = code, Name = "Ten percent", PercentValue = 10,
        StartLocal = DateTime.UtcNow.AddHours(7).AddDays(-1), EndLocal = DateTime.UtcNow.AddHours(7).AddDays(1) };
    private static async Task<tblOrder> Order(KDContext db, bool member = true)
    {
        var booking = new tblBooking { IdBranch = 1, IdCustomer = member ? 1 : null, IdStatus = 2, isActive = true, BookingDate = DateTime.Today,
            Branch = (await db.tblBranch.FindAsync(1))!, Customer = member ? (await db.tblCustomer.FindAsync(1))! : null! };
        var order = new tblOrder { Booking = booking, IdCustomer = booking.IdCustomer, TotalAmount = 500000, OriginalAmount = 500000,
            OrderDate = DateTime.Now, Status = 1, PaymentMethod = "Chưa xác định", IsPristineDraft = false };
        db.Add(order); db.Add(new tblOrder_detail { Order = order, IdMenuItem = 1, Quantity = 1, PriceSale = 500000, OriginalPrice = 500000, Amount = 500000 });
        await db.SaveChangesAsync(); return order;
    }

    public static async Task RunAsync()
    {
        var options = Options();
        await using (var db = new MemoryDb(options))
        {
            await Fixtures(db);
            var catalog = new PromotionCatalogService(db);
            var id = await catalog.SaveAsync(Form());
            Check((await db.tblPromotion.FindAsync(id))!.Code == "PROMO10", "catalog normalizes Code");
            await Reject(() => catalog.SaveAsync(Form("PROMO10")), "duplicate Code");
            await Reject(() => catalog.SaveAsync(new PromotionFormModel { Code = "BAD", Name = "Bad", ApplyToAllBranches = false, PercentValue = 10 }), "branch required");
            Check((await catalog.OffersAsync(1, 500000)).Single().DiscountAmount == 50000, "only eligible offers");
            await Reject(() => catalog.QuoteAsync(1, 500000, "missing"), "nonexistent");
            var p = (await db.tblPromotion.FindAsync(id))!;
            p.StartAtUtc = DateTime.UtcNow.AddDays(1); await db.SaveChangesAsync();
            await Reject(() => catalog.QuoteAsync(1, 500000, p.Code), "not started");
            p.StartAtUtc = DateTime.UtcNow.AddDays(-2); p.EndAtUtc = DateTime.UtcNow.AddDays(-1); await db.SaveChangesAsync();
            await Reject(() => catalog.QuoteAsync(1, 500000, p.Code), "expired");
            p.EndAtUtc = DateTime.UtcNow.AddDays(1); p.IsActive = false; await db.SaveChangesAsync();
            await Reject(() => catalog.QuoteAsync(1, 500000, p.Code), "disabled");
            p.IsActive = true; p.ApplyToAllBranches = false; p.Branches.Add(new tblPromotionBranch { IdBranch = 2 }); await db.SaveChangesAsync();
            await Reject(() => catalog.QuoteAsync(1, 500000, p.Code), "wrong branch");
            db.tblPromotionBranch.RemoveRange(p.Branches); p.Branches.Clear(); p.ApplyToAllBranches = true; p.MinOrderAmount = 600000; await db.SaveChangesAsync();
            await Reject(() => catalog.QuoteAsync(1, 500000, p.Code), "minimum");
            p.MinOrderAmount = 0; p.MaxDiscountAmount = 30000; await db.SaveChangesAsync();
            Check((await catalog.QuoteAsync(1, 500000, p.Code)).DiscountAmount == 30000, "discount cap");
            p.MaxDiscountAmount = null; await db.SaveChangesAsync();
            var member = new MembershipService(db); var gateway = new LocalGateway(); var settlement = new MomoSettlementService(db, gateway, member);
            var service = new OrderPromotionService(db, settlement); var order = await Order(db, member: true);
            db.Add(new tblMembershipCard { IdCard = 1, IdCustomer = 1, CardNumber = "OFFLINE", Points = 100, Status = "Active", CreatedDate = DateTime.Now }); await db.SaveChangesAsync();
            await service.ApplyAsync(order.IdOrder, " promo10 ");
            Check(order.PromotionDiscountAmount == 50000 && order.PayableAmount == 450000, "apply persisted snapshot");
            var edit = Form("PROMO10"); edit.Id = id; edit.RowVersion = Convert.ToBase64String(p.RowVersion); edit.Name = "New catalog title"; edit.PercentValue = 20;
            await catalog.SaveAsync(edit);
            Check(order.Promotion!.PromotionNameSnapshot == "Ten percent" && order.PromotionDiscountAmount == 50000, "catalog edit preserves historical snapshot");
            var badRename = Form("RENAMED"); badRename.Id = id; badRename.RowVersion = Convert.ToBase64String(p.RowVersion);
            await Reject(() => catalog.SaveAsync(badRename), "used Code cannot be renamed");
            edit.PercentValue = 10; edit.RowVersion = Convert.ToBase64String(p.RowVersion); await catalog.SaveAsync(edit);
            await service.ApplyAsync(order.IdOrder, "PROMO10");
            Check(await db.tblOrderPromotion.CountAsync(o => o.IdOrder == order.IdOrder) == 1, "reapply one snapshot");
            var version = Convert.ToBase64String(p.RowVersion);
            await Reject(() => catalog.DeleteUnusedAsync(id, version), "used promotion cannot be deleted");
            await service.RemoveAsync(order.IdOrder); Check(order.Promotion == null && order.PayableAmount == 500000, "remove");
            await service.ApplyAsync(order.IdOrder, "PROMO10");
            order.Promotion!.QuoteExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1); order.Promotion.AppliedAtUtc = DateTime.UtcNow.AddMinutes(-5); await db.SaveChangesAsync();
            RejectSync(() => PromotionMoney.ConfirmForPayment(order, DateTime.UtcNow), "expired quote");
            await service.ApplyAsync(order.IdOrder, "PROMO10"); Check(order.Promotion!.QuoteExpiresAtUtc > DateTime.UtcNow, "refresh expired quote");
            order.PointsRedeemed = 20; order.RedeemAmount = 20000; PromotionMoney.ConfirmForPayment(order, DateTime.UtcNow);
            await using (var hold = await db.Database.BeginTransactionAsync()) { await new PromotionUsageService(db, settlement).ReserveAsync(order); await hold.CommitAsync(); }
            var payment = new tblMomoPayment { IdOrder = order.IdOrder, PartnerCode = "OFFLINE", RequestId = "request", MomoOrderId = "momo", OrderInfo = "Offline", ExtraData = "snapshot", PaymentMethod = "Ví MoMo",
                OrderTotal = 500000, RedeemPoints = 20, RedeemAmount = 20000, Amount = 430000, State = MomoPaymentState.Pending };
            db.Add(payment); await db.SaveChangesAsync();
            await Reject(() => service.RemoveAsync(order.IdOrder), "pending locks removal");
            await Reject(() => service.ApplyAsync(order.IdOrder, "PROMO10"), "pending locks applying");
            // Simulate passage of time; the already confirmed request keeps its snapshot.
            order.Promotion!.AppliedAtUtc = DateTime.UtcNow.AddHours(-2); order.Promotion.ConfirmedAtUtc = DateTime.UtcNow.AddHours(-2).AddMinutes(1); order.Promotion.QuoteExpiresAtUtc = DateTime.UtcNow.AddHours(-1); p.IsActive = false; await db.SaveChangesAsync();
            var callback = new MomoCallbackModel { PartnerCode = "OFFLINE", RequestId = "request", OrderId = "momo", OrderInfo = "Offline", ExtraData = "snapshot", Amount = 430000, TransId = 12345, ResultCode = 0, OrderType = "momo_wallet", Signature = "offline-valid" };
            Check(await settlement.ProcessAsync(callback), "late authenticated callback");
            Check(order.PaymentTime.HasValue && order.PointsEarned == 43 && order.PayableAmount == 430000, "paid and earned on net");
            Check(await settlement.ProcessAsync(callback), "duplicate callback ACK");
            Check(await db.tblPointHistory.CountAsync() == 2 && (await db.tblMembershipCard.FindAsync(1))!.Points == 123, "no duplicate use/earn");
            callback.Amount = 430001; Check(!await settlement.ProcessAsync(callback), "wrong callback amount rejected"); callback.Amount = 430000;
            callback.Signature = "invalid"; Check(!await settlement.ProcessAsync(callback), "signature rejected");
            Check(OrderRevenue.RecordedAmount(order, new[] { payment, payment }) == 430000, "revenue uses one receipt, no double deduction");
            await Reject(() => service.RemoveAsync(order.IdOrder), "paid immutable");
            var cash = await Order(db); p.IsActive = true; await db.SaveChangesAsync(); await service.ApplyAsync(cash.IdOrder, "PROMO10");
            await using (var tx = await db.Database.BeginTransactionAsync()) { cash.TotalCost = cash.AmountAfterPromotion; await new PromotionUsageService(db, settlement).ReserveAsync(cash); await settlement.MarkOrderPaidAsync(cash, "Tiền mặt"); await tx.CommitAsync(); }
            Check(cash.TotalCost == 450000 && OrderRevenue.RecordedAmount(cash, []) == 450000, "cash and report net");
            var money = await OrderMoneyDisplay.BuildAsync(db, settlement, cash);
            Check(money.PayableAmount == 450000 && money.PromotionDiscountAmount == 50000 && money.RecordedAmount == 450000, "invoice money");
            var voided = await Order(db); voided.VoidedAtUtc = DateTime.UtcNow; await db.SaveChangesAsync();
            await Reject(() => service.ApplyAsync(voided.IdOrder, "PROMO10"), "void");
            var empty = new tblOrder { Booking = new tblBooking { IdBranch = 1, isActive = true, IdStatus = 2, BookingDate = DateTime.Today }, TotalAmount = 0, OriginalAmount = 0, OrderDate = DateTime.Now, Status = 1 };
            db.Add(empty); await db.SaveChangesAsync(); await Reject(() => service.ApplyAsync(empty.IdOrder, "PROMO10"), "empty Order");
            var unusedId = await catalog.SaveAsync(Form("UNUSED")); var unused = (await db.tblPromotion.FindAsync(unusedId))!;
            await catalog.SetActiveAsync(unusedId, false, Convert.ToBase64String(unused.RowVersion)); Check(!unused.IsActive, "deactivate program");
            await catalog.SetActiveAsync(unusedId, true, Convert.ToBase64String(unused.RowVersion)); Check(unused.IsActive, "activate program");
            await catalog.DeleteUnusedAsync(unusedId, Convert.ToBase64String(unused.RowVersion)); Check(await db.tblPromotion.FindAsync(unusedId) == null, "delete unused only");
        }
        await HttpAsync();
        Console.WriteLine($"PASS: {checks} integration assertions, isolated EF InMemory + HTTP; no SQL Server, no DDL, no Seeder.");
    }
    private static void RejectSync(Action action, string label) { try { action(); } catch (OrderValueException) { checks++; return; } throw new Exception(label); }

    private static async Task HttpAsync()
    {
        var options = Options(); await using (var db = new MemoryDb(options)) await Fixtures(db);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = Directory.GetCurrentDirectory(), ApplicationName = typeof(CartController).Assembly.GetName().Name, EnvironmentName = "Development" });
        builder.Logging.ClearProviders(); builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        foreach (var section in new[] { "BookingOrderRead", "BookingOrderCreation", "OrderSettlement", "BookingFinish", "BookingTableAssignment", "OrderVoid" }) builder.Configuration[section + ":AllowedBranchesByUser:1:0"] = "1";
        builder.Configuration["Security:BranchesByUser:1:0"] = "1";
        var globalModules = PermissionCatalog.Modules.Keys.Where(PermissionCatalog.GlobalOnly).ToArray();
        for (int i = 0; i < globalModules.Length; i++) builder.Configuration[$"Security:GlobalModulesByUser:1:{i}"] = globalModules[i];
        builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AccessControl>();
        builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, PermissionHandler>();
        builder.Services.AddScoped<KDContext>(_ => new MemoryDb(options));
        builder.Services.AddScoped<IMembershipService, MembershipService>(); builder.Services.AddSingleton<IMomoPaymentService, LocalGateway>();
        builder.Services.AddSingleton<IBookingNotificationService, SilentNotifications>(); builder.Services.AddScoped<MomoSettlementService>();
        builder.Services.AddScoped<OrderPromotionService>(); builder.Services.AddScoped<PromotionCatalogService>();
        builder.Services.AddScoped<BookingSelfCancellationService>();
        builder.Services.Configure<KD_Restaurant.Options.BookingWorkflowOptions>(_=>{});
        builder.Services.AddLocalization(o => o.ResourcesPath = "Resources");
        builder.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();
        builder.Services.AddScoped<CustomerPresentationService>();
        builder.Services.AddScoped<DeliveryOrderService>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddControllersWithViews(o => o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(CartController).Assembly); builder.Services.AddDistributedMemoryCache(); builder.Services.AddSession();
        builder.Services.AddAuthentication("Offline").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("Offline", _ => { }); builder.Services.AddAuthorization();
        await using var app = builder.Build(); app.UseMiddleware<KD_Restaurant.Localization.CustomerUiCultureMiddleware>(); app.UseSession(); app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
        app.MapControllerRoute("areas", "{area:exists}/{controller=Home}/{action=Index}/{id?}"); app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var guest = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(address) };
        using var admin = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() }) { BaseAddress = new Uri(address) }; admin.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
        async Task<(string Html, string Token)> Page(HttpClient client, string path)
        {
            var response = await client.GetAsync(path); var html = await response.Content.ReadAsStringAsync();
            Check(response.StatusCode == HttpStatusCode.OK, "render " + path + " status " + response.StatusCode + " " + html[..Math.Min(html.Length, 180)]);
            var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            Check(token.Length > 0, "CSRF token " + path); return (html, WebUtility.HtmlDecode(token));
        }
        async Task<HttpResponseMessage> Post(HttpClient client, string url, string token, Dictionary<string, string> values)
        {
            values["__RequestVerificationToken"] = token;
            var response=await client.PostAsync(url,new FormUrlEncodedContent(values));
            if(url=="/Cart/PlaceOrder"&&response.StatusCode==HttpStatusCode.Redirect&&response.Headers.Location?.ToString().Contains("BookingCheckout")==true)
            {
                var draft=await Page(client,response.Headers.Location.ToString());
                var key=Regex.Match(draft.Html,"name=\"requestKey\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
                Check(Guid.TryParse(key,out _),"Booking Draft key rendered before explicit confirmation");
                response=await client.PostAsync("/Cart/SubmitBooking",new FormUrlEncodedContent(new Dictionary<string,string>{["requestKey"]=key,["paymentMethod"]="IN_STORE",["__RequestVerificationToken"]=draft.Token}));
            }
            return response;
        }
        try
        {
            Check((await guest.GetAsync("/Admin/Promotion")).StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, "anonymous admin denied");
            admin.DefaultRequestHeaders.Remove("X-Test-Role"); admin.DefaultRequestHeaders.Add("X-Test-Role", "Staff");
            Check((await admin.GetAsync("/Admin/Promotion")).StatusCode == HttpStatusCode.Forbidden, "staff admin denied");
            admin.DefaultRequestHeaders.Remove("X-Test-Role"); admin.DefaultRequestHeaders.Add("X-Test-Role", "Admin");
            var create = await Page(admin, "/Admin/Promotion/Create");
            var fields = new Dictionary<string, string> { ["Code"] = " web10 ", ["Name"] = "Web ten percent", ["DiscountType"] = "1", ["PercentValue"] = "10", ["MinOrderAmount"] = "0", ["ApplyToAllBranches"] = "true", ["IsActive"] = "true", ["StartLocal"] = DateTime.UtcNow.AddHours(7).AddDays(-1).ToString("s"), ["EndLocal"] = DateTime.UtcNow.AddHours(7).AddDays(1).ToString("s") };
            foreach (var invalidLimit in new[] { "0", "-1", "1.5" })
            {
                var invalidFields = new Dictionary<string, string>(fields) { ["Code"] = "BADLIMIT", ["MaxUsesPerCustomer"] = invalidLimit };
                Check((await Post(admin, "/Admin/Promotion/Create", create.Token, invalidFields)).StatusCode == HttpStatusCode.OK, "invalid customer limit returns validation view: " + invalidLimit);
                await using var verify = new MemoryDb(options);
                Check(!await verify.tblPromotion.AnyAsync(p => p.Code == "BADLIMIT"), "invalid customer limit is not persisted");
            }
            fields["MaxUsesPerCustomer"] = "3";
            var saved = await Post(admin, "/Admin/Promotion/Create", create.Token, fields); Check(saved.StatusCode == HttpStatusCode.Redirect, "admin create POST");
            var detail = await Page(admin, saved.Headers.Location!.ToString()); Check(detail.Html.Contains("WEB10"), "normalized catalog visible");
            var editPage = await Page(admin, "/Admin/Promotion/Edit/1");
            var versionMatch = Regex.Match(editPage.Html, "name=\"RowVersion\"[^>]*value=\"([^\"]+)\"");
            var editFields = new Dictionary<string, string>(fields) { ["Id"] = "1", ["Name"] = "Updated web title", ["RowVersion"] = WebUtility.HtmlDecode(versionMatch.Groups[1].Value) };
            Check((await Post(admin, "/Admin/Promotion/Edit/1", editPage.Token, editFields)).StatusCode == HttpStatusCode.Redirect, "admin edit POST");
            var filtered = await admin.GetAsync("/Admin/Promotion?search=WEB10&status=active&page=1"); Check(filtered.StatusCode == HttpStatusCode.OK && (await filtered.Content.ReadAsStringAsync()).Contains("Updated web title"), "admin search/status/pagination");
            Check((await admin.PostAsync("/Admin/Promotion/ToggleStatus", new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = "1", ["active"] = "false" }))).StatusCode == HttpStatusCode.BadRequest, "missing CSRF denied");
            await using (var db = new MemoryDb(options)) { var permission = await db.tblRolePermission.FindAsync(1, PermissionKeys.PromotionManagement); permission!.IsAllowed = false; await db.SaveChangesAsync(); }
            Check((await admin.GetAsync("/Admin/Promotion")).StatusCode == HttpStatusCode.Forbidden, "Admin still requires promotion permission");
            await using (var db = new MemoryDb(options)) { var permission = await db.tblRolePermission.FindAsync(1, PermissionKeys.PromotionManagement); permission!.IsAllowed = true; await db.SaveChangesAsync(); }
            var cart = await Page(guest, "/Cart");
            var loginRequired = await Post(guest, "/Cart/PreviewPromotion", cart.Token, new() { ["branchId"] = "1", ["code"] = "WEB10" });
            Check(loginRequired.StatusCode == HttpStatusCode.Redirect && loginRequired.Headers.Location!.ToString().Contains("/Account/Login"), "guest promotion requires login");
            cart = await Page(admin, "/Cart");
            await admin.PostAsync("/Cart/AddToCart", new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = "1", ["quantity"] = "1" }));
            cart = await Page(admin, "/Cart");
            await Post(admin, "/Cart/PreviewPromotion", cart.Token, new() { ["branchId"] = "1", ["code"] = "web10", ["remove"] = "false", ["IdCustomer"] = "9999" });
            cart = await Page(admin, "/Cart"); Check(cart.Html.Contains("WEB10") && cart.Html.Contains("450"), "server cart quote visible");
            var placed = await Post(admin, "/Cart/PlaceOrder", cart.Token, new() { ["IdBranch"] = "1", ["BookingDate"] = BookingSchedule.VietnamNow.Date.AddDays(1).ToString("yyyy-MM-dd"), ["TimeSlot"] = "18:30", ["NumberGuests"] = "2", ["FullName"] = "HTTP member", ["PhoneNumber"] = "0900000000", ["Email"] = "guest@example.invalid", ["Note"] = "Offline" });
            Check(placed.StatusCode == HttpStatusCode.Redirect && placed.Headers.Location!.ToString().Contains("BookingConfirmation"), "Draft submission confirms in-store booking without receipt");
            int orderId, bookingId;
            await using (var db = new MemoryDb(options)) { var o = await db.tblOrder.SingleAsync(); orderId = o.IdOrder; bookingId = o.IdBooking!.Value; Check(o.PromotionDiscountAmount == 50000 && o.TotalAmount == 500000 && o.IdCustomer == 1, "persisted quote uses backend customer despite forged ID"); }
            var checkout = await Page(admin,"/Cart/Checkout/"+orderId); Check(checkout.Html.Contains("WEB10") && WebUtility.HtmlDecode(checkout.Html).Contains("Gỡ mã"), "checkout picker");
            using var stranger = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(address) };
            Check((await stranger.GetAsync("/Cart/Checkout/" + orderId)).StatusCode == HttpStatusCode.NotFound, "other guest cannot access order");
            var removed = await Post(admin, "/Cart/ApplyPromotion", checkout.Token, new() { ["id"] = orderId.ToString(), ["remove"] = "true" });
            Check(removed.StatusCode == HttpStatusCode.Redirect, "HTTP remove response");
            checkout = await Page(admin, "/Cart/Checkout/" + orderId);
            await using (var db = new MemoryDb(options)) Check((await db.tblOrder.SingleAsync()).Promotion == null && await db.tblOrderPromotion.CountAsync() == 0, "HTTP remove persisted snapshot");
            await Post(admin, "/Cart/ApplyPromotion", checkout.Token, new() { ["id"] = orderId.ToString(), ["code"] = "WEB10", ["remove"] = "false" });
            var current = await Page(admin, $"/Admin/Bookings/CurrentOrder?bookingId={bookingId}&orderId={orderId}");
            Check(current.Html.Contains("id=\"orderPromotionCode\"") && WebUtility.HtmlDecode(current.Html).Contains("Gỡ mã"), "employee promotion controls enabled");
            var employeeRemove = await Post(admin, "/Admin/Bookings/ApplyPromotion", current.Token, new() { ["bookingId"] = bookingId.ToString(), ["orderId"] = orderId.ToString(), ["remove"] = "true", ["redirect"] = "true" });
            Check(employeeRemove.StatusCode == HttpStatusCode.Redirect, "employee remove POST");
            await using (var db = new MemoryDb(options)) Check((await db.tblOrder.SingleAsync()).Promotion == null, "employee remove persisted");
            await Post(admin, "/Admin/Bookings/ApplyPromotion", current.Token, new() { ["bookingId"] = bookingId.ToString(), ["orderId"] = orderId.ToString(), ["code"] = "WEB10", ["redirect"] = "true" });
            await using (var db = new MemoryDb(options)) Check((await db.tblOrder.SingleAsync()).PromotionDiscountAmount == 50000, "employee apply persisted");
            await using(var db=new MemoryDb(options)){var b=await db.tblBooking.FindAsync(bookingId);var now=BookingSchedule.VietnamNow;b!.BookingDate=now.Date;b.TimeSlot=now.ToString("HH:mm");await db.SaveChangesAsync();}
            await Post(admin, "/Admin/Bookings/AssignTable", current.Token, new() { ["BookingId"] = bookingId.ToString(), ["TableId"] = "1" });
            await Post(admin, "/Admin/Bookings/CheckIn", current.Token, new() { ["bookingId"] = bookingId.ToString(), ["orderId"] = orderId.ToString() });
            current = await Page(admin, $"/Admin/Bookings/CurrentOrder?bookingId={bookingId}&orderId={orderId}");
            int detailId; await using (var db = new MemoryDb(options)) detailId = await db.tblOrder_detail.Select(d => d.Id).SingleAsync();
            var edited = await Post(admin, "/Admin/Bookings/UpdateOrderItem", current.Token, new() { ["BookingId"] = bookingId.ToString(), ["OrderId"] = orderId.ToString(), ["DetailId"] = detailId.ToString(), ["Quantity"] = "2", ["Remove"] = "false" });
            Check(edited.StatusCode == HttpStatusCode.OK, "HTTP edit items");
            await using (var db = new MemoryDb(options)) { var o = await db.tblOrder.SingleAsync(); Check(o.TotalAmount == 1000000 && o.PromotionDiscountAmount == 100000 && o.PayableAmount == 900000, "server requotes after item edit"); }
            current = await Page(admin, $"/Admin/Bookings/CurrentOrder?bookingId={bookingId}&orderId={orderId}");
            var paid = await Post(admin, "/Admin/Bookings/SettleOrder", current.Token, new() { ["BookingId"] = bookingId.ToString(), ["OrderId"] = orderId.ToString(), ["PaymentMethod"] = "Tiền mặt", ["AmountGiven"] = "1000000", ["PrintReceipt"] = "true" });
            Check(paid.StatusCode == HttpStatusCode.OK, "HTTP cash settlement");
            var paidAgain = await Post(admin, "/Admin/Bookings/SettleOrder", current.Token, new() { ["BookingId"] = bookingId.ToString(), ["OrderId"] = orderId.ToString(), ["PaymentMethod"] = "Tiền mặt", ["AmountGiven"] = "1000000" });
            Check((await paidAgain.Content.ReadAsStringAsync()).Contains("\"alreadyPaid\":true"), "repeated cash settlement idempotent");
            var invoice = await admin.GetAsync($"/Admin/Bookings/Invoice?bookingId={bookingId}&orderId={orderId}"); var invoiceHtml = await invoice.Content.ReadAsStringAsync();
            Check(invoice.StatusCode == HttpStatusCode.OK && invoiceHtml.Contains("WEB10") && invoiceHtml.Contains("900"), "rendered invoice discount/net");
            await using (var db = new MemoryDb(options))
                Check(!await new RestaurantStatisticsService(db).Paid(db.tblBranch).AnyAsync(x => x.Id == orderId), "cash before service ends is not revenue");
            // A separate additional Order must not inherit WEB10 from the paid Order.
            var additional = await Post(admin, "/Admin/Bookings/CreateAdditionalOrder", current.Token, new() { ["BookingId"] = bookingId.ToString(), ["MenuItemId"] = "1", ["Quantity"] = "1" });
            Check(additional.StatusCode == HttpStatusCode.OK, "additional order POST");
            int additionalId;
            await using (var db = new MemoryDb(options)) { var extra = await db.tblOrder.SingleAsync(o => o.IdOrder != orderId); additionalId = extra.IdOrder; Check(extra.Promotion == null && extra.PayableAmount == 500000, "additional Order has no inherited promotion"); }
            await Post(admin, "/Admin/Bookings/SettleOrder", current.Token, new() { ["BookingId"] = bookingId.ToString(), ["OrderId"] = additionalId.ToString(), ["PaymentMethod"] = "Tiền mặt", ["AmountGiven"] = "500000" });
            await Post(admin, "/Admin/Bookings/FinishBooking", current.Token, new() { ["bookingId"] = bookingId.ToString() });
            await using (var db = new MemoryDb(options)) { var b = await db.tblBooking.FindAsync(bookingId); var o = await db.tblOrder.SingleAsync(o => o.IdOrder == orderId); Check(b!.IdStatus == 4 && b.ServiceEndedAtUtc.HasValue && o.TotalCost == 900000 && o.PaymentTime.HasValue, "complete booking after exact cash settlement"); }
            var revenue = await admin.GetAsync("/Admin/Home?range=tatca"); Check(revenue.StatusCode == HttpStatusCode.OK, "revenue page renders");
            Check((await revenue.Content.ReadAsStringAsync()).Contains("900.000") || (await revenue.Content.ReadAsStringAsync()).Contains("900,000"), "revenue reflects net cash");
            int momoId;
            await using (var db = new MemoryDb(options))
            {
                var customer = (await db.tblCustomer.FindAsync(1))!; customer.IdUser = 1;
                db.Add(new tblMembershipCard { IdCard = 1, IdCustomer = 1, CardNumber = "HTTP-MEMBER", Points = 100, Status = "Active", CreatedDate = DateTime.Now });
                momoId = (await Order(db, member: true)).IdOrder;
            }
            var momoPage = await Page(admin, "/Cart/Checkout/" + momoId);
            await Post(admin, "/Cart/ApplyPromotion", momoPage.Token, new() { ["id"] = momoId.ToString(), ["code"] = "WEB10" });
            momoPage = await Page(admin, "/Cart/Checkout/" + momoId);
            var momoRequest = await Post(admin, "/Cart/ConfirmPayment", momoPage.Token, new() { ["id"] = momoId.ToString(), ["paymentMethod"] = "MOMO", ["redeemPoints"] = "20" });
            Check(momoRequest.StatusCode == HttpStatusCode.Redirect && momoRequest.Headers.Location!.Host == "gateway.invalid", "HTTP MoMo redirect");
            var gateway = (LocalGateway)app.Services.GetRequiredService<IMomoPaymentService>();
            Check(gateway.LastRequest?.Amount == 430000, "MoMo sends actual persisted payable");
            var pendingPage = await Page(admin, "/Cart/Checkout/" + momoId); Check(!pendingPage.Html.Contains("id=\"orderPromotionCode\""), "pending picker locked");
            MomoCallbackModel callback;
            await using (var db = new MemoryDb(options))
            {
                var payment = await db.tblMomoPayment.SingleAsync(p => p.IdOrder == momoId); var o = await db.tblOrder.SingleAsync(o => o.IdOrder == momoId);
                Check(payment.Amount == 430000 && o.Promotion!.ConfirmedAtUtc.HasValue && payment.RedeemPoints == 20, "request persisted before gateway");
                o.Promotion!.AppliedAtUtc = DateTime.UtcNow.AddHours(-2); o.Promotion.ConfirmedAtUtc = DateTime.UtcNow.AddHours(-2).AddMinutes(1); o.Promotion.QuoteExpiresAtUtc = DateTime.UtcNow.AddHours(-1);
                var program = await db.tblPromotion.SingleAsync(); program.IsActive = false; await db.SaveChangesAsync();
                callback = new MomoCallbackModel { PartnerCode = payment.PartnerCode, RequestId = payment.RequestId, OrderId = payment.MomoOrderId, Amount = payment.Amount, OrderInfo = payment.OrderInfo, ExtraData = payment.ExtraData, OrderType = "momo_wallet", ResultCode = 0, TransId = 98765, Signature = "offline-valid" };
            }
            Check((await guest.PostAsJsonAsync("/Cart/MomoNotify", callback)).StatusCode == HttpStatusCode.NoContent, "HTTP late IPN");
            Check((await guest.PostAsJsonAsync("/Cart/MomoNotify", callback)).StatusCode == HttpStatusCode.NoContent, "HTTP duplicate IPN");
            await using (var db = new MemoryDb(options))
            {
                var o = await db.tblOrder.SingleAsync(o => o.IdOrder == momoId); var card = await db.tblMembershipCard.FindAsync(1);
                Check(o.PaymentTime.HasValue && o.PointsEarned == 43 && card!.Points == 123 && await db.tblPointHistory.CountAsync(h => h.ReferenceId == momoId) == 2, "HTTP IPN exactly one debit and credit");
                Check(OrderRevenue.RecordedAmount(o, await db.tblMomoPayment.ToListAsync()) == 430000, "HTTP paid MoMo actual revenue");
            }
            momoPage = await Page(admin, "/Cart/Checkout/" + momoId);
            var reconciled = await Post(admin, "/Cart/ReconcilePayment", momoPage.Token, new() { ["id"] = momoId.ToString() });
            Check(reconciled.StatusCode == HttpStatusCode.Redirect, "HTTP recheck paid receipt");
            await guest.PostAsync("/Cart/AddToCart", new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = "1", ["quantity"] = "1" }));
            var guestCart = await Page(guest, "/Cart");
            var guestOrder = await Post(guest, "/Cart/PlaceOrder", guestCart.Token, new() { ["IdBranch"] = "1", ["BookingDate"] = BookingSchedule.VietnamNow.Date.AddDays(1).ToString("yyyy-MM-dd"),
                ["TimeSlot"] = "18:30", ["NumberGuests"] = "2", ["FullName"] = "Isolated guest", ["PhoneNumber"] = "0900000000", ["Email"] = "guest@example.invalid" });
            Check(guestOrder.StatusCode == HttpStatusCode.Redirect && guestOrder.Headers.Location!.ToString().Contains("BookingConfirmation"), "guest no-promotion in-store booking still allowed");
            int guestOrderId;await using(var db=new MemoryDb(options))guestOrderId=await db.tblOrder.Where(o=>o.Booking.Customer.IdUser==null).Select(o=>o.IdOrder).SingleAsync();
            var guestCheckout = await Page(guest,"/Cart/Checkout/"+guestOrderId);
            Check(!guestCheckout.Html.Contains("id=\"orderPromotionCode\"") && guestCheckout.Html.Contains("/Account/Login"), "guest checkout asks for login");
            await using (var db = new MemoryDb(options))
            {
                var own = await db.tblOrder.Include(o => o.Booking).ThenInclude(b => b.Customer).SingleAsync(o => o.Booking.Customer.IdUser == null);
                Check(own.Promotion == null && own.PayableAmount == 500000, "guest financial rules unchanged");
                var rejected = await Post(guest, "/Cart/ApplyPromotion", guestCheckout.Token, new() { ["id"] = own.IdOrder.ToString(), ["code"] = "WEB10", ["IdCustomer"] = "1" });
                Check(rejected.StatusCode == HttpStatusCode.Redirect && rejected.Headers.Location!.ToString().Contains("/Account/Login"), "forged customer cannot bypass login");
            }
            var ownHistory = await Page(admin, "/Reservations");
            Check(WebUtility.HtmlDecode(ownHistory.Html).Contains("Lịch sử đặt bàn") && !ownHistory.Html.Contains("Isolated guest"), "customer history renders only linked ownership");
            guestCart = await Page(guest, "/Cart");
            var onlyBooking = await Post(guest, "/Cart/PlaceOrder", guestCart.Token, new() { ["IdBranch"] = "1", ["BookingDate"] = BookingSchedule.VietnamNow.Date.AddDays(1).ToString("yyyy-MM-dd"),
                ["TimeSlot"] = "19:30", ["NumberGuests"] = "2", ["FullName"] = "No-menu guest", ["PhoneNumber"] = "0900000000", ["Email"] = "guest@example.invalid", ["reservationOnly"] = "true" });
            Check(onlyBooking.StatusCode == HttpStatusCode.Redirect && onlyBooking.Headers.Location!.ToString().Contains("BookingConfirmation"), "no-menu reservation does not redirect to checkout");
            var confirmation = await guest.GetAsync(onlyBooking.Headers.Location); Check(confirmation.StatusCode == HttpStatusCode.OK, "created guest booking confirmation capability");
            int onlyBookingId;
            await using (var db = new MemoryDb(options))
            {
                onlyBookingId = await db.tblBooking.Where(b => b.Customer.FullName == "No-menu guest").Select(b => b.IdBooking).SingleAsync();
                Check(!await db.tblOrder.AnyAsync(o => o.IdBooking == onlyBookingId), "no-menu request creates no Order");
                Check(!await db.tblOrder_detail.AnyAsync(d => d.Order.IdBooking == onlyBookingId) && !await db.tblMomoPayment.AnyAsync(p => p.Order.IdBooking == onlyBookingId), "no-menu request creates no detail/payment");
            }
            Check((await stranger.GetAsync("/Cart/BookingConfirmation/"+onlyBookingId)).StatusCode == HttpStatusCode.NotFound, "guest confirmation ID substitution denied");
            Check((await admin.GetAsync("/Reservations/Details/"+onlyBookingId)).StatusCode == HttpStatusCode.NotFound, "account cannot claim guest booking by ID");
            var bookingPage = await Page(admin, "/Admin/Bookings/Details/"+onlyBookingId);
            Check(WebUtility.HtmlDecode(bookingPage.Html).Contains("Chưa đặt món"), "admin no-Order details renders empty state");
            await using(var db=new MemoryDb(options)){var b=await db.tblBooking.FindAsync(onlyBookingId);var now=BookingSchedule.VietnamNow;b!.BookingDate=now.Date;b.TimeSlot=now.ToString("HH:mm");await db.SaveChangesAsync();}
            await Post(admin, "/Admin/Bookings/AssignTable", bookingPage.Token, new() { ["BookingId"] = onlyBookingId.ToString(), ["TableId"] = "1" });
            var checkin = await Post(admin, "/Admin/Bookings/CheckIn", bookingPage.Token, new() { ["bookingId"] = onlyBookingId.ToString() });
            Check((await checkin.Content.ReadAsStringAsync()).Contains("\"success\":true"), "no-Order booking can check in");
            var checkinAgain = await Post(admin, "/Admin/Bookings/CheckIn", bookingPage.Token, new() { ["bookingId"] = onlyBookingId.ToString() });
            Check((await checkinAgain.Content.ReadAsStringAsync()).Contains("\"success\":true"), "no-Order check-in repeat remains safe");
            await using (var db = new MemoryDb(options)) Check(!await db.tblOrder.AnyAsync(o => o.IdBooking == onlyBookingId) &&
                await db.tblBooking.AnyAsync(b => b.IdBooking == onlyBookingId && b.IdStatus == 2 && b.ServiceStartedAtUtc != null), "check-in records service clock but never empty Draft");
            var noOrderService = await Page(admin, "/Admin/Bookings/CurrentOrder?bookingId="+onlyBookingId);
            Check(WebUtility.HtmlDecode(noOrderService.Html).Contains("Gọi món / tạo Order đầu tiên"),"no-order service screen offers first actual dish");
            var firstDish = await Post(admin, "/Admin/Bookings/CreateAdditionalOrder", noOrderService.Token, new() { ["BookingId"] = onlyBookingId.ToString(), ["MenuItemId"] = "1", ["Quantity"] = "1" });
            Check((await firstDish.Content.ReadAsStringAsync()).Contains("\"success\":true"), "first actual dish creates Order after check-in");
            await using (var db = new MemoryDb(options)) Check(await db.tblOrder.CountAsync(o => o.IdBooking == onlyBookingId && o.tblOrder_detail.Any()) == 1, "first Order committed with actual item");
            var memberCart = await Page(admin, "/Cart");
            var memberReservation = await Post(admin, "/Cart/PlaceOrder", memberCart.Token, new() { ["IdBranch"]="1", ["BookingDate"]=BookingSchedule.VietnamNow.Date.AddDays(1).ToString("yyyy-MM-dd"),
                ["TimeSlot"]="23:00", ["NumberGuests"]="2", ["FullName"]="No-menu member", ["PhoneNumber"]="0900000000", ["Email"]="member@example.invalid", ["reservationOnly"]="true" });
            Check(memberReservation.StatusCode==HttpStatusCode.Redirect && memberReservation.Headers.Location!.ToString().Contains("BookingConfirmation"), "authenticated member no-menu booking");
            int memberReservationId;
            await using(var db = new MemoryDb(options))
            {
                memberReservationId=await db.tblBooking.Where(b=>b.IdCustomer==1 && !b.tblOrder.Any()).Select(b=>b.IdBooking).SingleAsync();
                db.AddRange(new tblRole {IdRole=2,RoleName="Customer"},new tblUser {IdUser=2,IdRole=2,UserName="other-fixture",Password="fixture",IsActive=true},new tblCustomer {IdCustomer=2000,IdUser=2,IsActive=true}); await db.SaveChangesAsync();
            }
            var memberDetails = await Page(admin,"/Reservations/Details/"+memberReservationId);
            Check(WebUtility.HtmlDecode(memberDetails.Html).Contains("Bạn chưa đặt món trong lần đặt bàn này"),"member history no-order empty state");
            using var otherCustomer = new HttpClient(new HttpClientHandler {AllowAutoRedirect=false}) {BaseAddress=new Uri(address)};
            otherCustomer.DefaultRequestHeaders.Add("X-Test-Role","Customer"); otherCustomer.DefaultRequestHeaders.Add("X-Test-User","2");
            Check((await otherCustomer.GetAsync("/Reservations/Details/"+memberReservationId+"?CustomerId=1")).StatusCode==HttpStatusCode.NotFound,"forged customer id cannot read another customer booking");
            Check((await guest.GetAsync("/Reservations")).StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Redirect,"anonymous history denied");
            Check((await admin.GetAsync("/Admin/Bookings/Invoice?bookingId="+memberReservationId)).StatusCode!=HttpStatusCode.OK,"no invoice for no-order booking");
            var invoiceHistory=await Page(admin,"/Admin/Book/History");
            Check(WebUtility.HtmlDecode(invoiceHistory.Html).Contains("Order và hóa đơn") && WebUtility.HtmlDecode(invoiceHistory.Html).Contains("Chưa đặt món"),"invoice list preserves no-order booking without a fake invoice");
        }
        finally { await app.StopAsync(); }
    }
}
