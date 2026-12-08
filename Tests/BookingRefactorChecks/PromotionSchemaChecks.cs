using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class PromotionSchemaChecks
{
    public static async Task RunAsync()
    {
        // No supplied connection strings or existing databases are accepted.
        var database = "KD_PromoSchema_Isolated_" + Guid.NewGuid().ToString("N");
        var connection = new SqlConnectionStringBuilder { DataSource = @"(localdb)\MSSQLLocalDB", InitialCatalog = "master",
            IntegratedSecurity = true, TrustServerCertificate = true, Pooling = false };
        Console.WriteLine("Isolated promotion schema fixture: " + database);
        await using (var master = new SqlConnection(connection.ConnectionString))
        {
            await master.OpenAsync(); await using var command = master.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{database}]"; await command.ExecuteNonQueryAsync();
        }
        connection.InitialCatalog = database;
        var options = new DbContextOptionsBuilder<KDContext>().UseSqlServer(connection.ConnectionString).Options;
        var results = new List<string>();
        void Check(bool condition, string name) { if (!condition) throw new Exception(name); results.Add(name); }
        async Task Blocked(Func<Task> action, string name)
        { try { await action(); } catch (PromotionSchemaUnavailableException) { Check(true, name); return; } throw new Exception("Expected schema block: " + name); }
        int promoId, cashId, momoId, bookingId, historicalId, historicalBooking;
        await using (var db = new SqlFixture(options))
        {
            Check(db.Database.GetDbConnection().Database == database && connection.DataSource == @"(localdb)\MSSQLLocalDB", "New GUID LocalDB target only");
            foreach (var batch in Regex.Split(db.Database.GenerateCreateScript(), @"(?im)^\s*GO\s*$"))
                if (!string.IsNullOrWhiteSpace(batch)) await db.Database.ExecuteSqlRawAsync(batch);
            var schema = await PromotionSchema.ReadAsync(db);
            Check(schema.Ready, "Complete SQL model schema ready: " + string.Join(",", schema.Issues));
            await PromotionCustomerUsageChecks.Fixtures(db);
            (await db.tblRole.SingleAsync()).RoleName = "Admin";
            db.AddRange(new tblMenuCategory { IdCategory = 1, Title = "Fixture", IsActive = true },
                new tblMenuItem { IdMenuItem = 1, IdCategory = 1, Title = "Fixture meal", Price = 100000, IsActive = true });
            await db.SaveChangesAsync();
            var settlement = PromotionCustomerUsageChecks.Settlement(db);
            var promo = await PromotionCustomerUsageChecks.Order(db);
            var cash = await PromotionCustomerUsageChecks.Order(db);
            var momo = await PromotionCustomerUsageChecks.Order(db);
            foreach (var detail in await db.tblOrder_detail.ToListAsync()) detail.IdMenuItem = 1;
            await db.SaveChangesAsync();
            await new OrderPromotionService(db, settlement).ApplyAsync(promo.IdOrder, "LIMIT");
            promoId = promo.IdOrder; cashId = cash.IdOrder; momoId = momo.IdOrder; bookingId = promo.IdBooking!.Value;
            Check(promo.TotalAmount == 100000 && promo.PromotionDiscountAmount == 10000 && promo.PayableAmount == 90000, "Complete schema quote formula unchanged");
            var historical = await PromotionCustomerUsageChecks.Order(db, customer: 2);
            historical.tblOrder_detail.Single().IdMenuItem = 1;
            await db.SaveChangesAsync();
            await new OrderPromotionService(db, settlement).ApplyAsync(historical.IdOrder, "LIMIT");
            await using (var tx = await PaymentTransaction.BeginAsync(db))
            {
                await new PromotionUsageService(db, settlement).ReserveAsync(historical);
                historical.TotalCost = historical.PayableAmount;
                await settlement.MarkOrderPaidAsync(historical, "Tiền mặt"); await tx.CommitAsync();
            }
            historicalId = historical.IdOrder; historicalBooking = historical.IdBooking!.Value;
        }
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = typeof(CartController).Assembly.FullName,
            ContentRootPath = Directory.GetCurrentDirectory(), EnvironmentName = "Development" });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Security:SuperAdminUserIds:0"] = "1" });
        builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddHttpContextAccessor(); builder.Services.AddScoped<AccessControl>();
        builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, PermissionHandler>();
        builder.Services.AddScoped<KDContext>(_ => new SqlFixture(options));
        builder.Services.AddScoped<IMembershipService, MembershipService>();
        builder.Services.AddSingleton<IMomoPaymentService, LocalGateway>();
        builder.Services.AddSingleton<IBookingNotificationService, SilentNotifications>();
        builder.Services.AddScoped<MomoSettlementService>(); builder.Services.AddScoped<OrderPromotionService>(); builder.Services.AddScoped<PromotionCatalogService>();
        builder.Services.AddControllersWithViews(o => o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(CartController).Assembly);
        builder.Services.AddDistributedMemoryCache(); builder.Services.AddSession();
        builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions, BrowserFixtureAuthentication>("Fixture", _ => { });
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseSession(); app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
        app.MapControllerRoute("areas", "{area:exists}/{controller=Home}/{action=Index}/{id?}");
        app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
        await app.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() }) {
            BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        async Task<(string Html, string Token)> Page(string path)
        {
            var response = await client.GetAsync(path); var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Check(response.StatusCode == HttpStatusCode.OK, "HTTP 200 " + path);
            var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            return (html, token);
        }
        async Task<HttpResponseMessage> Post(string path, string token, Dictionary<string, string> data)
        { data["__RequestVerificationToken"] = token; return await client.PostAsync(path, new FormUrlEncodedContent(data)); }
        async Task Missing(string label)
        {
            await using var db = new SqlFixture(options);
            Check(!(await PromotionSchema.ReadAsync(db)).Ready, label + " explicitly unavailable");
            var page = await Page($"/Admin/Bookings/CurrentOrder?bookingId={bookingId}&orderId={promoId}");
            Check(page.Html.Contains("Khuyến mãi chưa sẵn sàng") && page.Html.Contains("LIMIT") && !page.Html.Contains("id=\"orderPromotionCode\""), label + " page retains snapshot and shows unavailable");
            await Blocked(() => new PromotionCatalogService(db).OffersAsync(1, 100000), label + " catalog cannot return unverified offers");
            var settlement = PromotionCustomerUsageChecks.Settlement(db);
            await Blocked(() => new OrderPromotionService(db, settlement).RemoveAsync(promoId), label + " cannot remove snapshot");
            await Blocked(() => new OrderPromotionService(db, settlement).ApplyAsync(cashId, "LIMIT"), label + " cannot apply or bypass quota");
            var rejected = await Post("/Admin/Bookings/SettleOrder", page.Token, new() { ["BookingId"] = bookingId.ToString(), ["OrderId"] = promoId.ToString(), ["AmountGiven"] = "100000", ["PaymentMethod"] = "Tiền mặt" });
            var rejectionBody = await rejected.Content.ReadAsStringAsync();
            Check(rejected.StatusCode == HttpStatusCode.Conflict && JsonDocument.Parse(rejectionBody).RootElement.GetProperty("message").GetString()!.Contains("chưa sẵn sàng"), label + " promo Cash blocked explicitly: " + rejectionBody);
            var checkout = await Page("/Cart/Checkout/" + promoId);
            var momo = await Post("/Cart/ConfirmPayment", checkout.Token, new() { ["id"] = promoId.ToString(), ["paymentMethod"] = "momo", ["redeemPoints"] = "0" });
            Check(momo.StatusCode == HttpStatusCode.Redirect, label + " promo MoMo safely returns to checkout");
            Check(!await db.tblMomoPayment.AnyAsync(p => p.IdOrder == promoId), label + " no external payment request persisted");
            var retained = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == promoId);
            Check(retained.PaymentTime == null && retained.PromotionDiscountAmount == 10000 && retained.PayableAmount == 90000, label + " snapshot and unpaid totals retained");
        }
        try
        {
            var complete = await Page($"/Admin/Bookings/CurrentOrder?bookingId={bookingId}&orderId={promoId}");
            Check(complete.Html.Contains("id=\"orderPromotionCode\"") && !complete.Html.Contains("Khuyến mãi chưa sẵn sàng"), "Complete schema CurrentOrder offers enabled");
            var initialCart = await Page("/Cart");
            await Post("/Cart/AddToCart", initialCart.Token, new() { ["id"] = "1", ["quantity"] = "1" });
            await Post("/Cart/PreviewPromotion", initialCart.Token, new() { ["branchId"] = "1", ["code"] = "LIMIT" });
            await using (var db = new SqlFixture(options))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.tblPromotionUsage NOCHECK CONSTRAINT CK_tblPromotionUsage_State;");
            await using (var db = new SqlFixture(options))
                Check(!(await PromotionSchema.ReadAsync(db)).Ready, "Disabled CHECK cannot certify schema ready");
            await using (var db = new SqlFixture(options))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.tblPromotionUsage WITH CHECK CHECK CONSTRAINT CK_tblPromotionUsage_State; DROP INDEX IX_tblPromotionUsage_IdOrder ON dbo.tblPromotionUsage;");
            await using (var db = new SqlFixture(options))
                Check(!(await PromotionSchema.ReadAsync(db)).Ready, "Missing active-use unique index cannot certify schema ready");
            await using (var db = new SqlFixture(options))
                await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IX_tblPromotionUsage_IdOrder ON dbo.tblPromotionUsage(IdOrder) WHERE State < 2;");
            await using (var db = new SqlFixture(options))
                Check((await PromotionSchema.ReadAsync(db)).Ready, "Fresh context observes restored constraints without restarting app");
            // Only this new isolated database is changed to simulate deployment gaps.
            await using (var db = new SqlFixture(options))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.tblPromotion DROP CONSTRAINT CK_tblPromotion_MaxUsesPerCustomer; ALTER TABLE dbo.tblPromotion DROP COLUMN MaxUsesPerCustomer;");
            await Missing("Missing column only");
            await using (var db = new SqlFixture(options))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.tblPromotion ADD MaxUsesPerCustomer int NULL;");
            await using (var db = new SqlFixture(options))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.tblPromotion ADD CONSTRAINT CK_tblPromotion_MaxUsesPerCustomer CHECK (MaxUsesPerCustomer IS NULL OR MaxUsesPerCustomer > 0); DROP TABLE dbo.tblPromotionUsage;");
            await Missing("Missing usage table only");
            await using (var db = new SqlFixture(options))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.tblPromotion DROP CONSTRAINT CK_tblPromotion_MaxUsesPerCustomer; ALTER TABLE dbo.tblPromotion DROP COLUMN MaxUsesPerCustomer;");
            await Missing("Missing column and table");
            var heldCart = await Page("/Cart");
            Check(heldCart.Html.Contains("Mã đã chọn:") && heldCart.Html.Contains("LIMIT") && heldCart.Html.Contains("Bỏ mã khỏi giỏ hàng"), "Unverified session code retained with explicit user removal option");
            await Post("/Cart/PreviewPromotion", heldCart.Token, new() { ["branchId"] = "1", ["remove"] = "true" });
            var clearedCart = await Page("/Cart");
            Check(!clearedCart.Html.Contains("Mã đã chọn:"), "Explicit user removal clears cart selection only");
            Check((await client.GetAsync("/Admin/Promotion")).StatusCode == HttpStatusCode.ServiceUnavailable, "Catalog management explicitly unavailable instead of SQL 500");
            var historicalInvoice = await Page($"/Admin/Bookings/Invoice?bookingId={historicalBooking}&orderId={historicalId}");
            Check(historicalInvoice.Html.Contains("LIMIT") && (historicalInvoice.Html.Contains("90.000") || historicalInvoice.Html.Contains("90,000")), "Paid promotional invoice reads original snapshot without usage schema");
            var cashPage = await Page("/Cart/Checkout/" + cashId);
            int cashBooking;
            await using (var db = new SqlFixture(options))
            {
                cashBooking = (await db.tblOrder.SingleAsync(o => o.IdOrder == cashId)).IdBooking!.Value;
                await using var tx = await PaymentTransaction.BeginAsync(db);
                await new PromotionUsageService(db, PromotionCustomerUsageChecks.Settlement(db)).ReleaseAsync(cashId);
                await tx.CommitAsync();
                Check(true, "Unpaid non-promo release avoids missing usage table without fabricating a release");
            }
            await Page($"/Admin/Bookings/CurrentOrder?bookingId={cashBooking}&orderId={cashId}");
            var paid = await Post("/Admin/Bookings/SettleOrder", cashPage.Token, new() { ["BookingId"] = cashBooking.ToString(), ["OrderId"] = cashId.ToString(), ["AmountGiven"] = "100000", ["PaymentMethod"] = "Tiền mặt" });
            Check(paid.StatusCode == HttpStatusCode.OK && (await paid.Content.ReadAsStringAsync()).Contains("\"success\":true"), "Missing schema non-promo Cash settles normally");
            var invoice = await Page($"/Admin/Bookings/Invoice?bookingId={cashBooking}&orderId={cashId}");
            Check(invoice.Html.Contains("100.000") || invoice.Html.Contains("100,000"), "Missing schema paid invoice preserves amount");
            var momoPage = await Page("/Cart/Checkout/" + momoId);
            var requested = await Post("/Cart/ConfirmPayment", momoPage.Token, new() { ["id"] = momoId.ToString(), ["paymentMethod"] = "momo", ["redeemPoints"] = "0" });
            Check(requested.StatusCode == HttpStatusCode.Redirect, "Missing schema non-promo fake MoMo request succeeds");
            var gateway = (LocalGateway)app.Services.GetRequiredService<IMomoPaymentService>();
            Check(gateway.LastRequest?.Amount == 100000, "Offline gateway receives unchanged non-promo amount");
            await using (var db = new SqlFixture(options))
            {
                var payment = await db.tblMomoPayment.SingleAsync(p => p.IdOrder == momoId);
                Check(payment.State == MomoPaymentState.Pending && !await db.tblOrder.AnyAsync(o => o.IdOrder == momoId && o.PaymentTime != null), "Missing schema Pending stays unpaid and locked");
                await using var tx = await PaymentTransaction.BeginAsync(db);
                await new PromotionUsageService(db, PromotionCustomerUsageChecks.Settlement(db)).ReleaseAsync(cashId);
                await tx.CommitAsync();
            }
            var locked = await Page("/Cart/Checkout/" + momoId);
            Check(!locked.Html.Contains("id=\"orderPromotionCode\""), "Pending checkout never enables promo edit");
            await using (var db = new SqlFixture(options))
            {
                var payment = await db.tblMomoPayment.SingleAsync(p => p.IdOrder == momoId);
                payment.State = MomoPaymentState.NeedsReview;
                payment.TransId = 123456; payment.ResultCode = 0; payment.CompletedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }
            var review = await Page("/Cart/Checkout/" + momoId);
            Check(!review.Html.Contains("id=\"orderPromotionCode\""), "NeedsReview checkout never enables promo edit");
            async Task<MomoCallbackModel> Callback(int id, long transId)
            {
                await using var db = new SqlFixture(options);
                var p = await db.tblMomoPayment.SingleAsync(p => p.IdOrder == id);
                return new MomoCallbackModel { PartnerCode = p.PartnerCode, RequestId = p.RequestId, OrderId = p.MomoOrderId,
                    Amount = p.Amount, OrderInfo = p.OrderInfo, ExtraData = p.ExtraData, OrderType = "momo_wallet", ResultCode = 0,
                    TransId = transId, Signature = "offline-valid" };
            }
            var callback = await Callback(momoId, 123456);
            Check((await client.PostAsJsonAsync("/Cart/MomoNotify", callback)).StatusCode == HttpStatusCode.NoContent, "Missing schema non-promo fake MoMo callback ACK");
            await using (var db = new SqlFixture(options))
                Check(await db.tblMomoPayment.AnyAsync(p => p.IdOrder == momoId && p.State == MomoPaymentState.Succeeded && p.Amount == 100000) &&
                    await db.tblOrder.AnyAsync(o => o.IdOrder == momoId && o.PaymentTime != null && o.TotalAmount == 100000 && o.RedeemAmount == 0), "Missing schema non-promo callback settles unchanged amount");
            await using (var db = new SqlFixture(options))
            {
                var order = await db.tblOrder.SingleAsync(o => o.IdOrder == promoId);
                order.Promotion!.ConfirmedAtUtc = DateTime.UtcNow;
                order.PaymentMethod = "Ví MoMo";
                db.Add(new tblMomoPayment { IdOrder = promoId, RequestId = "isolated-existing-promo", MomoOrderId = "isolated-existing-promo",
                    PartnerCode = "OFFLINE", OrderInfo = "Isolated prior promo request", ExtraData = "fixture", Amount = 90000, OrderTotal = 100000,
                    PaymentMethod = "Ví MoMo", State = MomoPaymentState.Pending });
                await db.SaveChangesAsync();
            }
            var pendingPromoPage = await Page("/Cart/Checkout/" + promoId);
            var lastRequest = gateway.LastRequest;
            await Post("/Cart/ConfirmPayment", pendingPromoPage.Token, new() { ["id"] = promoId.ToString(), ["paymentMethod"] = "momo", ["redeemPoints"] = "0" });
            Check(ReferenceEquals(lastRequest, gateway.LastRequest), "Missing schema cannot reissue frozen promo Pending request to gateway");
            var promoCallback = await Callback(promoId, 123457);
            Check((await client.PostAsJsonAsync("/Cart/MomoNotify", promoCallback)).StatusCode == HttpStatusCode.NoContent, "Missing schema existing promo fake receipt ACK without SQL error");
            await using (var db = new SqlFixture(options))
                Check(await db.tblMomoPayment.AnyAsync(p => p.IdOrder == promoId && p.State == MomoPaymentState.NeedsReview && p.TransId == 123457) &&
                    await db.tblOrder.AnyAsync(o => o.IdOrder == promoId && o.PaymentTime == null) &&
                    await db.tblOrderPromotion.AnyAsync(p => p.IdOrder == promoId && p.DiscountAmount == 10000), "Missing schema promo receipt retained in NeedsReview; no paid marker or snapshot loss");
            File.WriteAllText("docs/PromotionSchemaCompatibilityTestEvidence.json", JsonSerializer.Serialize(new { CapturedAtUtc = DateTime.UtcNow,
                Server = connection.DataSource, Database = database, ProductionAccess = false, Gateway = "LocalGateway fake only", Results = results,
                EnsureCreated = false, MigrationsExecuted = false, Seeder = false, FixtureRetained = true }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"PASS: {results.Count} promotion schema/real SQL/HTTP assertions. Isolated fixture retained: {database}");
        }
        finally { await app.StopAsync(); }
    }
    private sealed class SqlFixture(DbContextOptions<KDContext> options) : KDContext(options)
    {
        protected override void OnModelCreating(ModelBuilder model)
        {
            base.OnModelCreating(model);
            foreach (var type in new[] { typeof(tblRole), typeof(tblUser), typeof(tblCustomer), typeof(tblBranch), typeof(tblBooking_status), typeof(tblMenuCategory), typeof(tblMenuItem) })
                foreach (var key in model.Entity(type).Metadata.FindPrimaryKey()!.Properties)
                { key.ValueGenerated = ValueGenerated.Never; key.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None); }
        }
    }
}
