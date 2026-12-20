using System.Net;
using MenuAdmin = KD_Restaurant.Areas.Admin.Controllers.MenuItemController;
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
        var ids = await db.tblMenuItem.AsNoTracking().Select(m => m.IdMenuItem).ToArrayAsync();
        var ratings = await MenuRatingService.LoadAsync(db, ids);
        Console.WriteLine($"Unrated={ids.Length-ratings.Count}, rated={string.Join(",",ratings.Select(x=>$"{x.Key}={x.Value.Display}/{x.Value.Count}"))}");
        foreach (var row in ratings)
        {
            var model = (MenuDetailViewModel)((ViewResult)await new MenuController(db).Details(row.Key)).Model!;
            if (model.Ratings[row.Key]!=row.Value || model.RatingBreakdown.Sum(x=>x.Count)!=row.Value.Count)
                throw new Exception("SQL summary/detail mismatch");
        }
        var menu = (ViewResult)await new MenuController(db).Index();
        if (menu.Model is not MenuPageViewModel page || !page.Items.Any()) throw new Exception("Empty menu");
        Console.WriteLine($"Menu total={page.TotalItems}, home IDs={string.Join(",", result.Featured.Select(x => x.IdMenuItem))}");
        Console.WriteLine($"PASS: real SQL homepage SELECT materialization; featured={result.Featured.Count}, combos={result.Combos.Count}, public promotions={result.Promotions.Count}, branches={result.Chrome.Branches.Count}. No business writes, host, SMTP or provider.");
    }
    internal sealed class Notices : Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
    {
        public IDictionary<string,object> LoadTempData(HttpContext context) => new Dictionary<string,object>();
        public void SaveTempData(HttpContext context, IDictionary<string,object> values) { }
    }

    private static async Task FeaturedChecks(Action<bool,string> check)
    {
        var options = new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var db = new KDContext(options);
        for (int i=1; i<=2; i++)
            db.Add(new tblMenuCategory { IdCategory=i, Title=$"Category {i}", IsActive=true });
        for (int i=1; i<=9; i++)
            db.Add(new tblMenuItem { IdMenuItem=i, Title=$"Dish {i}", IdCategory=i<=5?1:2, IsActive=true });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var data = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(new DefaultHttpContext(), new Notices());
        var admin = new MenuAdmin(NullLogger<MenuAdmin>.Instance, db) { TempData=data };
        var service = new CustomerPresentationService(db);
        async Task<string> Read() => ((FeaturedMenuViewModel)((ViewResult)await admin.Featured()).Model!).Revision;
        async Task Save(int?[] slots, bool success, string? revision=null)
        {
            data.Clear();
            await admin.Featured(slots, revision ?? await Read());
            db.ChangeTracker.Clear();
            check(data.ContainsKey(success ? "Success" : "Error"), "save result "+string.Join(",",slots));
        }
        check(new[]{"Manager","Staff","Customer"}.All(role => !KD_Restaurant.Security.PermissionCatalog.RoleAllows(role,"MenuItem","Featured"))
            && KD_Restaurant.Security.PermissionCatalog.RoleAllows("Admin","MenuItem","Featured"), "admin only");
        var post = typeof(MenuAdmin).GetMethods().Single(m=>m.Name=="Featured" && m.GetParameters().Length==2);
        check(post.IsDefined(typeof(ValidateAntiForgeryTokenAttribute),true) &&
            post.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute),true)
                .Cast<Microsoft.AspNetCore.Authorization.AuthorizeAttribute>().Any(a=>a.Roles=="Admin"), "POST authorization");
        var old = await Read();
        await Save([1,2,3,4,5,6],true);
        await Save([1,2,3,4,5,6,7],false);
        await Save([1,2,3,4,5,5],false);
        await Save([1,2,3,4,5,7],false,old);
        check(await Read()=="1,2,3,4,5,6","reload");
        await Save([2,1,3,4,5,6],true);
        await Save([2,1,3,4,5,7],true);
        check((await service.HomeAsync()).Featured.Select(m=>m.IdMenuItem).SequenceEqual(new[]{2,1,3,4,5,7}),"swap/replace");
        await Save([2,1,null,null,null,null],true);
        var filled = (await service.HomeAsync()).Featured;
        check(filled.Select(m=>m.IdMenuItem).Distinct().Count()==6 && filled.Count(m=>m.IdCategory==2)==3,"balanced fill");
        admin.IsActive(1,false);
        db.ChangeTracker.Clear();
        await Save([1,null,null,null,null,null],false);
        check((await service.HomeAsync()).Featured.All(m=>m.IdMenuItem!=1),"inactive item");
        admin.IsActive(1,true);
        db.ChangeTracker.Clear();
        check(await Read()=="2,0,0,0,0,0","reactivation");
        var categories = new KD_Restaurant.Areas.Admin.Controllers.MenuCategoryController(db) { TempData=data };
        categories.Update(new(){Id=1,Title="A",IsActive=false});
        db.ChangeTracker.Clear();
        await Save([2,null,null,null,null,null],false);
        var remaining = (await service.HomeAsync()).Featured;
        check(remaining.Count==4 && remaining.All(m=>m.IdCategory==2),"inactive category");
        categories.Update(new(){Id=1,Title="A",IsActive=true});
        db.ChangeTracker.Clear();
        check(await Read()==old,"category stays unpinned");
        var request = new DefaultHttpContext();
        request.Request.Form = new FormCollection(new Dictionary<string,Microsoft.Extensions.Primitives.StringValues>
            { ["Star"]="5", ["IsActive"]="true" });
        admin.ControllerContext = new ControllerContext { HttpContext=request };
        var forged = new tblMenuItem { Title="Extra", IdCategory=1, Star=5 };
        admin.Create(forged,null!);
        db.ChangeTracker.Clear();
        check(db.tblMenuItem.Single(m=>m.Title=="Extra").Star==0,"ignore injected star at creation");
        var original = db.tblMenuItem.Find(1)!;
        original.Star=4;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        admin.Edit(new tblMenuItem { IdMenuItem=1,Title="Updated",IdCategory=1,Star=5 },null,null);
        db.ChangeTracker.Clear();
        check(db.tblMenuItem.Any(m=>m.IdMenuItem==1 && m.Title=="Updated" && m.Star==4),"retain original star on edit");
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
        var dbOptions = new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("home-presentation-" + Guid.NewGuid()).ReplaceService<Microsoft.EntityFrameworkCore.Storage.IDbContextTransactionManager,MemoryTransactions>().Options;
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
        var store = new KDContext(new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        await using (store)
        {
            store.Add(new tblMenuCategory { IdCategory=1,Title="Food",IsActive=true });
            store.Add(new tblMenuItem { IdMenuItem=1,IdCategory=1,Title="Dish",Price=100,IsActive=true,Star=2 });
            void Vote(int? stars,bool? active) => store.Add(new tblMenuReview {IdMenuItem=1,Rating=stars,IsActive=active});
            Vote(null,true); Vote(0,true); Vote(6,true); Vote(1,false); Vote(2,null);
            await store.SaveChangesAsync();
            async Task<MenuRating> Current() => (await MenuRatingService.LoadAsync(store,[1])).GetValueOrDefault(1);
            Check(await Current()==default(MenuRating) && (await Current()).Display=="5.0","only valid votes count");
            Vote(4,true); Vote(5,true); await store.SaveChangesAsync();
            Check((await Current()).Display=="4.5","two votes");
            Vote(5,true); await store.SaveChangesAsync();
            var summary=await Current();
            Check(summary.Display=="4.7" && summary.Count==3 && summary.Votes(5)==2,"rounded average");
            var admin=new MenuAdmin(NullLogger<MenuAdmin>.Instance,store);
            var list=(MenuManagementViewModel)((ViewResult)admin.Index(null,null)).Model!;
            Check(list.Items.Single().Rating==summary,"admin uses live score");
            Check(typeof(tblMenuItem).GetProperty(nameof(tblMenuItem.Star))!.IsDefined(typeof(Microsoft.AspNetCore.Mvc.ModelBinding.BindNeverAttribute),true),"legacy star excluded");
            var detail=(MenuDetailViewModel)((ViewResult)await new MenuController(store).Details(1)).Model!;
            Check(detail.RatingBreakdown.First().Count==2 && Math.Abs(detail.RatingBreakdown.First().Percentage-200d/3)<0.001,"histogram");
            for(int i=0;i<6;i++) Vote(3,true);
            await store.SaveChangesAsync();
            var filtered=(MenuDetailViewModel)((ViewResult)await new MenuController(store).Details(1,3,2)).Model!;
            Check(filtered.Reviews.Count==1 && filtered.Reviews.Single().Rating==3 && filtered.Ratings[1].Count==9,"filter, paging, stable totals");
            for (int i=2; i<=16; i++)
                store.Add(new tblMenuItem { IdMenuItem=i, Title=$"Bánh {i:00}", IdCategory=1,
                    Price=i*100, PriceSale=i==16?50:null, IsActive=true });
            await store.SaveChangesAsync();
            var menu = new MenuController(store);
            async Task<MenuPageViewModel> Page(int page, string sort, string? q=null) =>
                (MenuPageViewModel)((ViewResult)await menu.Index(page,1,false,q,sort)).Model!;
            var low = await Page(1,"low");
            var more = await Page(2,"low");
            Check(low.Items[0].IdMenuItem==16 && more.Items.Last().IdMenuItem==15 &&
                low.Items.Concat(more.Items).Select(m=>m.IdMenuItem).Distinct().Count()==16,"global sale price and paging");
            Check((await Page(1,"high","banh")).Items.First().IdMenuItem==15 &&
                (await Page(1,"name","Bánh")).Items.First().IdMenuItem==2,"search and order across pages");
            Check((await Page(1,"rating")).Items.First().IdMenuItem==1,"real reviews precede display defaults");
            Check((await Page(1,"name","no such dish")).TotalItems==0,"no match");
            var cartContext = new DefaultHttpContext { Session=new MemorySession() };
            var cart = new CartController(store,null!,null!,NullLogger<CartController>.Instance,null!) { ControllerContext = new ControllerContext { HttpContext=cartContext } };
            await cart.AddToCart(1,2);
            Check(cartContext.Session.GetObjectFromJson<List<CartItem>>("Cart")!.Single().Quantity==2,"dish to cart");
        }
        await FeaturedChecks(Check);
        await HomeHttpChecks.RunAsync(dbOptions);
        Console.WriteLine($"PASS: {count} homepage catalog/weather assertions; InMemory and mock HTTP only, no real SQL/provider or business writes.");
    }
    private sealed class TestSessionFeature : Microsoft.AspNetCore.Http.Features.ISessionFeature { public ISession Session { get; set; } = null!; }
}
