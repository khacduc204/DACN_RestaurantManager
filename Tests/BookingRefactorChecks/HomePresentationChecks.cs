using System.Net;
using System.Text;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Mvc;
using KD_Restaurant.Controllers;
using KD_Restaurant.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using KD_Restaurant.ViewComponents;

internal static class HomePresentationChecks
{
    private sealed class MemorySession : ISession
    {
        private readonly Dictionary<string, byte[]> rows = [];
        public bool IsAvailable => true; public string Id => "home-fixture"; public IEnumerable<string> Keys => rows.Keys;
        public void Clear() => rows.Clear(); public void Remove(string key) => rows.Remove(key);
        public void Set(string key, byte[] value) => rows[key] = value;
        public bool TryGetValue(string key, out byte[] value) => rows.TryGetValue(key, out value!);
        public Task LoadAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CommitAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
    public static async Task RunSqlReadOnlyAsync()
    {
        const string connection = @"Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=true;TrustServerCertificate=true;ApplicationIntent=ReadOnly;Application Name=KD Homepage ReadOnly";
        await using var db = new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer(connection).Options);
        await db.Database.OpenConnectionAsync();
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),DB_NAME(),CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))";
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync() || !reader.GetString(0).Equals(@"KHACDUC204\SQLEXPRESS", StringComparison.OrdinalIgnoreCase) || reader.GetString(1) != "KD_Restaurant" || reader.GetString(2) != "ONLINE") throw new Exception("Wrong homepage read-only target");
        }
        var result = await new CustomerPresentationService(db).HomeAsync();
        if (db.ChangeTracker.Entries().Any()) throw new Exception("Read-only catalog unexpectedly tracks data");
        Console.WriteLine($"PASS: real SQL homepage SELECT materialization; featured={result.Featured.Count}, combos={result.Combos.Count}, public promotions={result.Promotions.Count}, branches={result.Chrome.Branches.Count}. No business writes, host, SMTP or provider.");
    }
    private sealed class Wire : HttpMessageHandler
    {
        public int Calls;
        public string Payload = "";
        public HttpStatusCode Status = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (request.RequestUri?.Host != "api.open-meteo.com") throw new Exception("Unexpected external host");
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Payload, Encoding.UTF8, "application/json") });
        }
    }
    public static async Task RunAsync()
    {
        var count = 0;
        void Check(bool ok, string label) { if (!ok) throw new Exception(label); count++; }
        var settings = new HomeWeatherOptions { DefaultBranchId = 1, Branches = new()
        {
            [1] = new() { Latitude = 18.1, Longitude = 105.1 },
            [3] = new() { Latitude = 21.1, Longitude = 106.1 },
            [4] = new() { Latitude = 18.1, Longitude = 105.1 }
        } };
        var wire = new Wire();
        using var http = new HttpClient(wire) { BaseAddress = new("https://api.open-meteo.com/"), Timeout = TimeSpan.FromSeconds(3) };
        using var cache = new MemoryCache(new MemoryCacheOptions());
        HomeWeatherClient Weather(HomeWeatherOptions o, IMemoryCache c) => new(http, c, Options.Create(o), NullLogger<HomeWeatherClient>.Instance);
        Check(!(await Weather(new(), cache).ReadAsync(1, "Fixture", default)).Available && wire.Calls == 0, "unconfigured coordinates cause no network request");
        Check(!(await Weather(new() { Branches = new() { [1] = new() { Latitude = double.NaN, Longitude = 105 } } }, cache).ReadAsync(1, "Fixture", default)).Available, "invalid coordinates refused");
        Check(!(await Weather(new() { Branches = new() { [1] = new() { Latitude = 20, Longitude = 181 } } }, cache).ReadAsync(1, "Fixture", default)).Available, "longitude range checked");
        wire.Payload = "{\"current\":{\"temperature_2m\":28.4,\"weather_code\":2,\"is_day\":1,\"time\":" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() + "}}";
        var weather = Weather(settings, cache);
        var reading = await weather.ReadAsync(1, "Fixture 1", default);
        Check(reading.Available && reading.Temperature == 28.4 && reading.Code == 2 && reading.UpdatedAtUtc.HasValue && !reading.Stale, "actual typed weather parsing");
        var calls = wire.Calls;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => weather.ReadAsync(1, "Fixture 1", default)));
        Check(wire.Calls == calls, "fresh location cache reused across concurrent reads");
        var other = await weather.ReadAsync(3, "Fixture 3", default);
        Check(wire.Calls == calls + 1 && other.BranchId == 3 && other.Location == "Fixture 3", "distinct coordinates have independent location cache");
        calls = wire.Calls;
        var shared = await weather.ReadAsync(4, "Fixture 4", default);
        Check(wire.Calls == calls && shared.BranchId == 4 && shared.Location == "Fixture 4", "same coordinates share data without leaking branch label/ID");
        wire.Status = HttpStatusCode.ServiceUnavailable;
        using var failedCache = new MemoryCache(new MemoryCacheOptions());
        var failed = Weather(settings, failedCache);
        var fallback = await failed.ReadAsync(1, "Fixture 1", default);
        Check(!fallback.Available && fallback.Temperature == null, "provider failure never invents weather");
        calls = wire.Calls; await failed.ReadAsync(1, "Fixture 1", default);
        Check(wire.Calls == calls, "negative cache prevents repeated outage requests");
        wire.Status = HttpStatusCode.OK; wire.Payload = "{\"current\":{\"temperature_2m\":30}}";
        using var invalidCache = new MemoryCache(new MemoryCacheOptions());
        Check(!(await Weather(settings, invalidCache).ReadAsync(1, "Fixture 1", default)).Available, "incomplete provider JSON handled safely");
        var dbOptions = new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("home-presentation-" + Guid.NewGuid()).Options;
        await using var db = new KDContext(dbOptions);
        var branch = new tblBranch { IdBranch = 1, BranchName = "Synthetic", IsActive = true, Address = "Synthetic address" };
        db.Add(branch); db.Add(new tblBranch { IdBranch = 2, IsActive = false });
        db.Add(new tblRestaurantInfo { Id = 1, ResName = "Fixture", OpenTime = TimeSpan.FromHours(9), CloseTime = TimeSpan.FromHours(23), OpeningDay = "Hàng ngày" });
        var category = new tblMenuCategory { IdCategory = 1, Title = "Fixture", IsActive = true }; db.Add(category);
        var dish = new tblMenuItem { IdMenuItem = 1, Title = "Fixture dish", Price = 100000, PriceSale = 90000, Category = category, IsActive = true }; db.Add(dish);
        db.Add(new tblMenuItem { IdMenuItem = 2, Title = "Hidden", Category = category, IsActive = false });
        foreach (var scope in new byte[] { 1, 2, 3 }) db.Add(new tblCombo { IdCombo = scope, Name = "Fixture " + scope, Price = 200000, OrderTypeScope = scope, IsActive = true, Items = [new() { IdMenuItem = 1, Quantity = 1, MenuItem = dish }] });
        var now = DateTime.UtcNow;
        db.Add(new tblPromotion { IdPromotion = 1, Name = "Public", Code = "PUBLIC", RowVersion = new byte[8], IsActive = true, ApplyToAllBranches = false, StartAtUtc = now.AddDays(-1), EndAtUtc = now.AddDays(1), Branches = [new() { IdBranch = 1, Branch = branch }] });
        db.Add(new tblPromotion { IdPromotion = 2, Name = "Expired", Code = "EXPIRED", RowVersion = new byte[8], IsActive = true, ApplyToAllBranches = true, StartAtUtc = now.AddDays(-2), EndAtUtc = now.AddDays(-1) });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new CustomerPresentationService(db);
        var home = await service.HomeAsync();
        Check(home.Chrome.Branches.Count == 1 && home.Chrome.Branches[0].IdBranch == 1, "inactive branches excluded");
        Check(home.Featured.Count == 1 && home.Featured[0].Category?.Title == "Fixture", "menu category loaded and inactive dish excluded");
        Check(home.Combos.Select(c => c.OrderTypeScope).Order().SequenceEqual(new byte[] { 1, 2, 3 }), "all public Combo serving scopes remain visible");
        Check(home.Promotions.Count == 1 && home.Promotions[0].Branches.Single().Branch.BranchName == "Synthetic", "only current public promotions, branch labels loaded");
        Check(ReferenceEquals(home.Chrome, await service.ChromeAsync()), "Home/header/footer share one scoped chrome result");
        Check(home.Chrome.Hours == "09:00 – 23:00", "actual restaurant hours preserved");
        Check(!db.ChangeTracker.Entries().Any(), "presentation reads remain no-tracking");
        db.Add(new tblBranch { IdBranch = 3, BranchName = "Active third", IsActive = true }); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var controller = new HomeController(db, NullLogger<HomeController>.Instance);
        var result = (JsonResult)await controller.Weather(weather, Options.Create(settings), null, default);
        Check(result.Value is HomeWeatherReading { BranchId: 1, Location: "Synthetic" }, "controller resolves valid default and database branch name");
        settings.DefaultBranchId = 3;
        Check(((JsonResult)await controller.Weather(weather, Options.Create(settings), null, default)).Value is HomeWeatherReading { BranchId: 3 }, "configured active default honored");
        settings.DefaultBranchId = 2;
        Check(((JsonResult)await controller.Weather(weather, Options.Create(settings), null, default)).Value is HomeWeatherReading { BranchId: 1 }, "inactive configured default falls back to first active branch");
        Check(((JsonResult)await controller.Weather(weather, Options.Create(settings), 3, default)).Value is HomeWeatherReading { BranchId: 3 }, "explicit valid branch wins over default");
        calls = wire.Calls;
        Check(await controller.Weather(weather, Options.Create(settings), 2, default) is NotFoundObjectResult, "inactive branch refused");
        Check(await controller.Weather(weather, Options.Create(settings), 4, default) is NotFoundObjectResult, "configured ID missing from database refused");
        Check(await controller.Weather(weather, Options.Create(settings), -1, default) is BadRequestObjectResult, "nonpositive ID refused");
        controller.ModelState.AddModelError("branchId", "not an integer");
        Check(await controller.Weather(weather, Options.Create(settings), null, default) is BadRequestObjectResult && wire.Calls == calls, "invalid model state never calls weather provider");
        controller.ModelState.Clear();
        settings.Branches.Remove(3);
        Check(((JsonResult)await controller.Weather(weather, Options.Create(settings), 3, default)).Value is HomeWeatherReading { BranchId: 3, Available: false, Temperature: null }, "active branch without coordinates keeps its own honest fallback");
        async Task<List<tblSlider>> Sliders() => (List<tblSlider>)((ViewViewComponentResult)await new SliderViewComponent(db).InvokeAsync()).ViewData!.Model!;
        Check((await Sliders()).Count == 0, "zero banners produce no synthetic database rows");
        db.AddRange(new tblSlider { IdSlider = 1, Title = "Later", ImagePath = "/assets/img/slider/OK.png", DisplayOrder = 2 },
            new tblSlider { IdSlider = 2, Title = "Hidden", ImagePath = "/hidden.png", DisplayOrder = 0, IsActive = false },
            new tblSlider { IdSlider = 3, Title = "First", ImagePath = "/first.png", DisplayOrder = 1 });
        await db.SaveChangesAsync();
        Check((await Sliders()).Select(s => s.IdSlider).SequenceEqual(new[] { 3, 1 }), "actual Slider component honors active flag and display order");
        var banner = await db.tblSlider.SingleAsync(s => s.IdSlider == 3); banner.Title = "Admin edited"; await db.SaveChangesAsync();
        Check((await Sliders())[0].Title == "Admin edited", "managed banner edits are read afresh");
        banner.IsActive = false; await db.SaveChangesAsync();
        Check((await Sliders()).Count == 1, "single active banner remains after hiding another");
        db.Add(new tblCombo { IdCombo = 10, Name = "Branch restricted", Price = 200000, OrderTypeScope = 3, ApplyToAllBranches = false,
            Items = [new() { IdMenuItem = 1, Quantity = 1 }], Branches = [new() { IdBranch = 1 }] });
        await db.SaveChangesAsync();
        var session = new MemorySession(); var selection = new HomeBranchSelection(db);
        await selection.SelectAsync(session, 1);
        Check(session.GetString("CartPromotionBranch") == "1", "empty cart uses existing branch preference only");
        session.SetObjectAsJson("Cart", new List<CartItem> { new() { IdCombo = 10, Quantity = 1, Price = 200000, OriginalPrice = 200000 } });
        session.SetInt32("CartOrderType", (int)OrderType.DineIn);
        var cartBefore = session.GetString("Cart");
        async Task Denied(int id, string label) { try { await selection.SelectAsync(session, id); throw new Exception(label); } catch (KD_Restaurant.Utilities.OrderValueException) { Check(session.GetString("CartPromotionBranch") == "1" && session.GetString("Cart") == cartBefore, label); } }
        await Denied(3, "branch-restricted Combo rejected without mutating cart or branch preference");
        await Denied(2, "inactive branch selection rejected");
        session.Remove("Cart"); cartBefore = null;
        session.SetObjectAsJson("BookingCheckoutDraft", new BookingCheckoutDraft { IdBranch = 1 });
        await Denied(3, "Booking Draft branch remains immutable through topbar");
        session.Remove("BookingCheckoutDraft"); session.SetObjectAsJson("AiDeliveryPreparation", new AiConversationContext { BranchId = 1 });
        session.SetObjectAsJson("Cart", new List<CartItem> { new() { IdMenuItem = 1, Quantity = 1, Price = 90000, OriginalPrice = 100000 } }); cartBefore = session.GetString("Cart");
        await Denied(3, "Delivery preparation branch remains unchanged"); session.Remove("Cart"); cartBefore = null;
        Check(HomeBranchSelection.Preferred(session) == 1, "stale preparation without cart does not override existing preference"); session.Remove("AiDeliveryPreparation");
        session.SetString("DeliveryQuote", "fixture quote"); await Denied(3, "active Delivery quote cannot silently move branches"); session.Remove("DeliveryQuote");
        await selection.SelectAsync(session, 3);
        Check(session.GetString("CartPromotionBranch") == "3" && !session.Keys.Except(new[] { "CartPromotionBranch", "CartOrderType" }).Any(), "successful switch introduces no duplicate branch session key");
        var context = new DefaultHttpContext(); context.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new TestSessionFeature { Session = session });
        var scoped = new CustomerPresentationService(db, new HttpContextAccessor { HttpContext = context }, Options.Create(settings));
        var changed = await scoped.HomeAsync();
        Check(changed.Chrome.SelectedBranchId == 3 && changed.Combos.All(c => c.IdCombo != 10) && changed.Promotions.Count == 0, "homepage catalog/promotions follow the committed active branch");
        Check(changed.Combos.Any(c => c.OrderTypeScope == 2), "branch filtering does not hide Combo by serving type");
        await HomeHttpChecks.RunAsync(dbOptions);
        Console.WriteLine($"PASS: {count} homepage catalog/weather assertions; InMemory and mock HTTP only, no real SQL/provider or business writes.");
    }
    private sealed class TestSessionFeature : Microsoft.AspNetCore.Http.Features.ISessionFeature { public ISession Session { get; set; } = null!; }
}
