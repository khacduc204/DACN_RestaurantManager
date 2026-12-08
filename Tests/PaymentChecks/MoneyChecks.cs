using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Controllers;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Extensions;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

internal static class MoneyChecks
{
    private sealed class FailDetailSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<tblOrder_detail>().Any(e => e.State == EntityState.Added))
                throw new DbUpdateException("BO-01 test-only late detail-save failure.");
            return ValueTask.FromResult(result);
        }
    }
    private static void Assert(bool ok, string label)
    {
        if (!ok) throw new Exception("BO-01 check failed: " + label);
        Console.WriteLine("BO01 PASS: " + label);
    }
    private static async Task<string> Snapshot(KDContext db)
    {
        async Task<object[]> Rows<T>() where T : class => (await db.Set<T>().AsNoTracking().ToListAsync())
            .Select(e => (object)db.Entry(e).Properties.OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue)).ToArray();
        return JsonSerializer.Serialize(new { Customers = await Rows<tblCustomer>(), Bookings = await Rows<tblBooking>(),
            Orders = await Rows<tblOrder>(), Details = await Rows<tblOrder_detail>(), Cards = await Rows<tblMembershipCard>(),
            Points = await Rows<tblPointHistory>(), Payments = await Rows<tblMomoPayment>() });
    }
    private static Dictionary<string, string> BookingFields(int branch) => new()
    {
        ["IdBranch"] = branch.ToString(), ["BookingDate"] = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["TimeSlot"] = "Tối 17:00 - 19:00", ["NumberGuests"] = "2", ["FullName"] = "BO01 guest",
        ["PhoneNumber"] = "0900000001", ["Email"] = "bo01@example.invalid", ["Note"] = "BO01 isolated check"
    };
    private static async Task<tblMenuItem> Item(KDContext db, int category, int price, int? sale)
    {
        var item = new tblMenuItem { IdCategory = category, Title = "BO01 dish", Price = price, PriceSale = sale,
            IsActive = true, CreatedDate = DateTime.Now, ModifiedDate = DateTime.Now };
        db.Add(item); await db.SaveChangesAsync(); return item;
    }
    private static async Task<tblBooking> Booking(KDContext db, int? customer = null)
    {
        var booking = new tblBooking { IdBranch = 1, IdCustomer = customer, IdStatus = 1, BookingDate = DateTime.Today, isActive = true };
        db.Add(booking); await db.SaveChangesAsync(); return booking;
    }

    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        var db = fixture.Db; db.ChangeTracker.Clear();
        var regular = await Item(db, 1, 100000, 0);
        var sale = await Item(db, 1, 100000, 80000);
        var cheap = await Item(db, 1, 1, 0);
        var huge = await Item(db, 1, int.MaxValue, 0);
        using var guest = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = new Uri(url) };
        using var admin = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = new Uri(url) };
        await admin.GetAsync("/__checks/login/3");
        async Task<string> Token(HttpClient client, string page)
        {
            using var response = await client.GetAsync(page);
            if (response.StatusCode != HttpStatusCode.OK) throw new Exception("Cannot render token page: " + page);
            var match = Regex.Match(await response.Content.ReadAsStringAsync(), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
            if (!match.Success) throw new Exception("Missing form token.");
            return WebUtility.HtmlDecode(match.Groups[1].Value);
        }
        async Task<HttpResponseMessage> Post(HttpClient client, string path, Dictionary<string, string> fields, bool adminToken = false)
        {
            fields["__RequestVerificationToken"] = await Token(client, adminToken ? "/Admin/Menu" : "/Account/Login");
            return await client.PostAsync(path, new FormUrlEncodedContent(fields));
        }
        async Task SetCart(string raw)
        {
            using var response = await guest.PostAsync("/__checks/money-cart", new StringContent(raw));
            if (response.StatusCode != HttpStatusCode.NoContent) throw new Exception("Cannot install fixture cart.");
        }
        async Task<string> Cart() => await guest.GetStringAsync("/__checks/money-cart");
        async Task Reject(string path, Dictionary<string, string> fields, bool adminRequest = false)
        {
            var before = await Snapshot(db); var session = await Cart();
            using var response = await Post(adminRequest ? admin : guest, path, fields, adminRequest);
            var rejected = !response.IsSuccessStatusCode;
            if (response.IsSuccessStatusCode)
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                rejected = json.RootElement.TryGetProperty("success", out var success) && !success.GetBoolean();
            }
            Assert(rejected && before == await Snapshot(db) && session == await Cart(), path + " rejects invalid values with unchanged DB, membership/ledger and cart");
        }
        await SetCart("[]");
        using (var added = await Post(guest, "/Cart/AddToCart", new() { ["id"] = regular.IdMenuItem.ToString(), ["quantity"] = "1" }))
            Assert(added.StatusCode == HttpStatusCode.OK, "AddToCart quantity=1 accepted");
        using (var cart = JsonDocument.Parse(await Cart()))
            Assert(cart.RootElement[0].GetProperty("Price").GetInt32() == 100000, "PriceSale=0 uses base price in cart snapshot");
        foreach (var q in new[] { "0", "-1", "2147483648" })
        {
            await Reject("/Cart/AddToCart", new() { ["id"] = regular.IdMenuItem.ToString(), ["quantity"] = q });
            await Reject("/Cart/UpdateQuantity", new() { ["id"] = regular.IdMenuItem.ToString(), ["quantity"] = q });
        }
        await Reject("/Cart/UpdateQuantity", new() { ["id"] = regular.IdMenuItem.ToString(), ["quantity"] = int.MaxValue.ToString() });
        await Reject("/Cart/AddToCart", new() { ["id"] = huge.IdMenuItem.ToString(), ["quantity"] = "1" }); // aggregate > int
        using (var added = await Post(guest, "/Cart/AddToCart", new() { ["id"] = sale.IdMenuItem.ToString(), ["quantity"] = "2" }))
            Assert(added.StatusCode == HttpStatusCode.OK, "positive promotion added");
        // Catalog changes after AddToCart must not reprice that cart at PlaceOrder.
        regular.Price = 999999; sale.PriceSale = 12345; await db.SaveChangesAsync();
        using (var placed = await Post(guest, "/Cart/PlaceOrder", BookingFields(1)))
            Assert(placed.StatusCode == HttpStatusCode.Redirect, "valid session cart creates an order through MVC");
        var placedOrder = await db.tblOrder.AsNoTracking().OrderByDescending(o => o.IdOrder).FirstAsync();
        var snapshots = await db.tblOrder_detail.AsNoTracking().Where(d => d.IdOrder == placedOrder.IdOrder).OrderBy(d => d.Id).ToListAsync();
        Assert(placedOrder.TotalAmount == 260000 && placedOrder.OriginalAmount == 300000 && snapshots[0].OriginalPrice == 100000 && snapshots[1].OriginalPrice == 100000 && snapshots[0].PriceSale == 100000 && snapshots[1].PriceSale == 80000,
            "PlaceOrder preserves both preexisting cart snapshots and exact totals despite catalog edits");

        foreach (var raw in new[]
        {
            JsonSerializer.Serialize(new[] { new CartItem { IdMenuItem = cheap.IdMenuItem, Quantity = 1, Price = 1 }, new CartItem { IdMenuItem = regular.IdMenuItem, Quantity = 0, Price = 100000 } }),
            JsonSerializer.Serialize(new[] { new CartItem { IdMenuItem = regular.IdMenuItem, Quantity = -1, Price = 100000 } }),
            JsonSerializer.Serialize(new[] { new CartItem { IdMenuItem = regular.IdMenuItem, Quantity = 2, Price = int.MaxValue } }),
            JsonSerializer.Serialize(new[] { new CartItem { IdMenuItem = regular.IdMenuItem, Quantity = 1, Price = int.MaxValue }, new CartItem { IdMenuItem = cheap.IdMenuItem, Quantity = 1, Price = 1 } }),
            JsonSerializer.Serialize(new[] { new CartItem { IdMenuItem = regular.IdMenuItem, Quantity = 1, Price = -1 } }),
            JsonSerializer.Serialize(new[] { new CartItem { IdMenuItem = int.MaxValue, Quantity = 1, Price = 1 } }),
            "[null]", "not-json"
        })
        {
            await SetCart(raw); await Reject("/Cart/PlaceOrder", BookingFields(1));
        }
        await SetCart(JsonSerializer.Serialize(new[] { new CartItem { IdMenuItem = cheap.IdMenuItem, Quantity = int.MaxValue, Price = 1, OriginalPrice = 1 } }));
        await Reject("/Cart/AddToCart", new() { ["id"] = cheap.IdMenuItem.ToString(), ["quantity"] = "1" }); // quantity addition overflow
        using (var placed = await Post(guest, "/Cart/PlaceOrder", BookingFields(1)))
            Assert(placed.StatusCode == HttpStatusCode.Redirect, "int.MaxValue amount/quantity boundary accepted without a business cap");
        Assert((await db.tblOrder.AsNoTracking().OrderByDescending(o => o.IdOrder).FirstAsync()).TotalAmount == int.MaxValue, "exact boundary total is persisted");
        var boundaryOrder = await db.tblOrder.AsNoTracking().OrderByDescending(o => o.IdOrder).FirstAsync();
        db.Add(new tblOrder_detail { IdOrder = boundaryOrder.IdOrder, IdMenuItem = cheap.IdMenuItem, Quantity = 1, PriceSale = 1, OriginalPrice = 1, Amount = 1 });
        await db.SaveChangesAsync();
        await Reject("/Cart/ConfirmPayment", new() { ["id"] = boundaryOrder.IdOrder.ToString(), ["paymentMethod"] = "BANK_TRANSFER" });
        // A verified fake IPN must retain its receipt, but cannot apply legacy invalid order money.
        var payment = new tblMomoPayment { IdOrder = boundaryOrder.IdOrder, PartnerCode = "test-partner", RequestId = "bo01-request",
            MomoOrderId = "bo01-order", Amount = int.MaxValue, OrderTotal = int.MaxValue, OrderInfo = "Test order", PaymentMethod = "Ví MoMo" };
        db.Add(payment); await db.SaveChangesAsync();
        var callback = Fixture.Callback(); callback.RequestId = payment.RequestId; callback.OrderId = payment.MomoOrderId;
        callback.Amount = payment.Amount; callback.TransId = 121212121212; callback.Signature = Fixture.Sign(callback);
        var pointCount = await db.tblPointHistory.CountAsync(); var points = (await db.tblMembershipCard.AsNoTracking().SingleAsync()).Points;
        using (var ipn = await guest.PostAsync("/Cart/MomoNotify", new StringContent(JsonSerializer.Serialize(callback), System.Text.Encoding.UTF8, "application/json")))
            Assert(ipn.StatusCode == HttpStatusCode.NoContent, "verified fake IPN acknowledges durable receipt for invalid legacy money");
        Assert((await db.tblMomoPayment.AsNoTracking().SingleAsync(p => p.Id == payment.Id)).State == MomoPaymentState.NeedsReview &&
            !(await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == boundaryOrder.IdOrder)).PaymentTime.HasValue &&
            await db.tblPointHistory.CountAsync() == pointCount && (await db.tblMembershipCard.AsNoTracking().SingleAsync()).Points == points,
            "invalid legacy detail total is not paid/awarded; receipt survives as NeedsReview");

        var empty = await Booking(db, 1);
        foreach (var q in new[] { "0", "-1" })
            await Reject("/Admin/Bookings/AddMenuItem", new() { ["BookingId"] = empty.IdBooking.ToString(), ["MenuItemId"] = regular.IdMenuItem.ToString(), ["Quantity"] = q }, true);
        await Reject("/Admin/Bookings/AddMenuItem", new() { ["BookingId"] = empty.IdBooking.ToString(), ["MenuItemId"] = huge.IdMenuItem.ToString(), ["Quantity"] = "2" }, true);
        regular.Price = 100000; sale.PriceSale = 80000; await db.SaveChangesAsync();
        foreach (var item in new[] { regular, sale })
        {
            using var added = await Post(admin, "/Admin/Bookings/AddMenuItem", new() { ["BookingId"] = empty.IdBooking.ToString(), ["MenuItemId"] = item.IdMenuItem.ToString(), ["Quantity"] = "2" }, true);
            using var addedJson = JsonDocument.Parse(await added.Content.ReadAsStringAsync());
            Assert(addedJson.RootElement.GetProperty("success").GetBoolean(), "Admin AddMenuItem accepts correct catalog price");
            var detail = await db.tblOrder_detail.AsNoTracking().Where(d => d.Order.IdBooking == empty.IdBooking && d.IdMenuItem == item.IdMenuItem).SingleAsync();
            var expectedPrice = item.IdMenuItem == regular.IdMenuItem ? 100000 : 80000;
            Assert(detail.PriceSale == expectedPrice && detail.Amount == expectedPrice * 2, "Admin snapshots base price for zero promotion, discounted price for positive promotion");
            foreach (var q in new[] { "0", "-1", int.MaxValue.ToString() })
                await Reject("/Admin/Bookings/UpdateOrderItem", new() { ["DetailId"] = detail.Id.ToString(), ["Quantity"] = q }, true);
            item.Price = 777777; item.PriceSale = 10000; await db.SaveChangesAsync();
            using var updated = await Post(admin, "/Admin/Bookings/UpdateOrderItem", new() { ["DetailId"] = detail.Id.ToString(), ["Quantity"] = "3" }, true);
            Assert(updated.StatusCode == HttpStatusCode.OK && (await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.Id == detail.Id)).Amount == expectedPrice * 3 &&
                (await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.Id == detail.Id)).PriceSale == expectedPrice, "Admin update preserves stored snapshot after catalog changes");
        }

        var aggregate = await Booking(db, 1);
        var aggregateOrder = new tblOrder { IdBooking = aggregate.IdBooking, IdCustomer = 1, OrderDate = DateTime.Now,
            TotalAmount = int.MaxValue, OriginalAmount = int.MaxValue };
        var high = new tblOrder_detail { Order = aggregateOrder, IdMenuItem = huge.IdMenuItem, Quantity = 1, PriceSale = int.MaxValue - 1, OriginalPrice = int.MaxValue - 1, Amount = int.MaxValue - 1 };
        var low = new tblOrder_detail { Order = aggregateOrder, IdMenuItem = cheap.IdMenuItem, Quantity = 1, PriceSale = 1, OriginalPrice = 1, Amount = 1 };
        db.AddRange(high, low); await db.SaveChangesAsync();
        await Reject("/Admin/Bookings/AddMenuItem", new() { ["BookingId"] = aggregate.IdBooking.ToString(), ["MenuItemId"] = cheap.IdMenuItem.ToString(), ["Quantity"] = "1" }, true);
        await Reject("/Admin/Bookings/UpdateOrderItem", new() { ["DetailId"] = low.Id.ToString(), ["Quantity"] = "2" }, true);
        using (var removed = await Post(admin, "/Admin/Bookings/UpdateOrderItem", new() { ["DetailId"] = low.Id.ToString(), ["Quantity"] = "1", ["Remove"] = "true" }, true))
            Assert(removed.StatusCode == HttpStatusCode.OK && !await db.tblOrder_detail.AnyAsync(d => d.Id == low.Id), "explicit Remove preserves delete UI while quantity=0 is rejected");
        // Fixture represents legacy corrupt data; CompleteOrder must fail before money/point writes.
        db.ChangeTracker.Clear();
        db.Add(new tblOrder_detail { IdOrder = aggregateOrder.IdOrder, IdMenuItem = cheap.IdMenuItem, Quantity = 2, PriceSale = 1, OriginalPrice = 1, Amount = 2 });
        await db.SaveChangesAsync();
        await Reject("/Admin/Bookings/CompleteOrder", new() { ["BookingId"] = aggregate.IdBooking.ToString(), ["AmountGiven"] = int.MaxValue.ToString(), ["PaymentMethod"] = "Tiền mặt" }, true);
        db.tblRolePermission.Add(new tblRolePermission { IdRole = 2, PermissionKey = PermissionKeys.Dashboard, IsAllowed = true });
        await db.SaveChangesAsync();
        using (var dashboard = await admin.GetAsync("/Admin/Home"))
            Assert(dashboard.StatusCode == HttpStatusCode.OK, "dashboard renders widened monetary aggregates through MVC");
        Console.WriteLine("Completed BO-01 HTTP checks with quantity, overflow, catalog/snapshot, atomic rejection and financial-state comparisons.");
    }

    public static async Task RunSqlAsync(DbContextOptions<KDContext> options)
    {
        await using var db = new KDContext(options);
        var status = new tblBooking_status(); var branch = new tblBranch { IsActive = true }; var category = new tblMenuCategory { Title = "BO01 SQL" };
        db.AddRange(status, branch, category); await db.SaveChangesAsync();
        var cheap = await Item(db, category.IdCategory, 1, 0);
        var sale = await Item(db, category.IdCategory, 100000, 80000);
        CartController Controller(KDContext independent, ISession session)
        {
            var http = new DefaultHttpContext { Session = session };
            var membership = new MembershipService(independent);
            return new CartController(independent, Fixture.Gateway(), membership, NullLogger<CartController>.Instance,
                new MomoSettlementService(independent, Fixture.Gateway(), membership))
            { ControllerContext = new ControllerContext { HttpContext = http }, Url = new TestUrlHelper(), TempData = new TempDataDictionary(http, new MemoryTempData()) };
        }
        Task<IActionResult> Place(CartController c) => c.PlaceOrder(branch.IdBranch, DateTime.Today.AddDays(1), "Tối 17:00 - 19:00", 2, "SQL BO01", "Guest", "0900000001", "bo01@example.invalid");
        foreach (var invalid in new[] {
            new CartItem { IdMenuItem = cheap.IdMenuItem, Quantity = 0, Price = 1 },
            new CartItem { IdMenuItem = cheap.IdMenuItem, Quantity = -1, Price = 1 },
            new CartItem { IdMenuItem = cheap.IdMenuItem, Quantity = 2, Price = int.MaxValue }
        })
        {
            var before = await Snapshot(db); var session = new MemorySession(); session.SetObjectAsJson("Cart", new List<CartItem> { invalid });
            await using var independent = new KDContext(options);
            Assert(await Place(Controller(independent, session)) is BadRequestObjectResult && before == await Snapshot(db), "SQL invalid cart rejected before any customer/booking/order/point/ledger write");
        }
        var boundarySession = new MemorySession(); boundarySession.SetObjectAsJson("Cart", new List<CartItem> { new() { IdMenuItem = cheap.IdMenuItem, Price = 1, OriginalPrice = 1, Quantity = int.MaxValue } });
        await using (var independent = new KDContext(options))
            Assert(await Place(Controller(independent, boundarySession)) is RedirectToActionResult, "SQL valid int.MaxValue cart commits");
        var boundary = await db.tblOrder.AsNoTracking().SingleAsync();
        Assert(boundary.TotalAmount == int.MaxValue && (await db.tblOrder_detail.AsNoTracking().SingleAsync()).Amount == int.MaxValue, "SQL int columns store exact boundary without wrapping");
        // Test-only fault after customer/booking/order intermediate SaveChanges, without changing SQL schema.
        var beforeFailure = await Snapshot(db);
        var sessionFailure = new MemorySession(); sessionFailure.SetObjectAsJson("Cart", new List<CartItem> { new() { IdMenuItem = cheap.IdMenuItem, Price = 1, OriginalPrice = 1, Quantity = 1 } });
        var failOptions = new DbContextOptionsBuilder<KDContext>(options).AddInterceptors(new FailDetailSave()).Options;
        await using (var independent = new KDContext(failOptions))
        {
            var failed = false;
            try { await Place(Controller(independent, sessionFailure)); }
            catch (DbUpdateException) { failed = true; }
            Assert(failed && beforeFailure == await Snapshot(db) && sessionFailure.GetString("Cart") != null, "SQL injected late save failure rolls back all PlaceOrder writes and keeps cart");
        }
        var sessionSale = new MemorySession();
        await using (var independent = new KDContext(options))
        {
            var controller = Controller(independent, sessionSale);
            controller.AddToCart(sale.IdMenuItem, 2);
            Assert(await Place(controller) is RedirectToActionResult, "SQL promotional cart commits");
        }
        var discounted = await db.tblOrder_detail.AsNoTracking().Where(d => d.IdMenuItem == sale.IdMenuItem).SingleAsync();
        Assert(discounted.PriceSale == 80000 && discounted.Amount == 160000, "SQL positive promotional price snapshot is exact");
        Assert(OrderMoney.CatalogPrice(100000, 0) == 100000 && OrderMoney.CatalogPrice(100000, 80000) == 80000 &&
            OrderMoney.SnapshotPrice(0, sale) == 0, "catalog promotion rule does not reprice a stored historical snapshot");
        var sumSession = new MemorySession();
        sumSession.SetObjectAsJson("Cart", new List<CartItem> { new() { IdMenuItem = cheap.IdMenuItem, Price = int.MaxValue, Quantity = 1 }, new() { IdMenuItem = sale.IdMenuItem, Price = 1, Quantity = 1 } });
        beforeFailure = await Snapshot(db);
        await using (var independent = new KDContext(options))
            Assert(await Place(Controller(independent, sumSession)) is BadRequestObjectResult && beforeFailure == await Snapshot(db), "SQL aggregate cart overflow rejected before writes");

        var empty = await Booking(db);
        var huge = await Item(db, category.IdCategory, int.MaxValue, 0);
        BookingsController Admin(KDContext independent) => new(independent, NullLogger<BookingsController>.Instance, new NoNotifications(),
            new MomoSettlementService(independent, Fixture.Gateway(), new MembershipService(independent)))
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }, Url = new TestUrlHelper() };
        beforeFailure = await Snapshot(db);
        await using (var independent = new KDContext(options))
            Assert(await Admin(independent).AddMenuItem(new BookingMenuRequest { BookingId = empty.IdBooking, MenuItemId = huge.IdMenuItem, Quantity = 2 }) is BadRequestObjectResult &&
                beforeFailure == await Snapshot(db), "SQL Admin multiplication overflow creates neither order nor detail");
        var order = new tblOrder { IdBooking = empty.IdBooking, OrderDate = DateTime.Now, TotalAmount = int.MaxValue };
        var small = new tblOrder_detail { Order = order, IdMenuItem = cheap.IdMenuItem, Quantity = 1, PriceSale = 1, OriginalPrice = 1, Amount = 1 };
        db.AddRange(small, new tblOrder_detail { Order = order, IdMenuItem = huge.IdMenuItem, Quantity = 1, PriceSale = int.MaxValue - 1, OriginalPrice = int.MaxValue - 1, Amount = int.MaxValue - 1 });
        await db.SaveChangesAsync(); beforeFailure = await Snapshot(db);
        await using (var independent = new KDContext(options))
            Assert(await Admin(independent).AddMenuItem(new BookingMenuRequest { BookingId = empty.IdBooking, MenuItemId = cheap.IdMenuItem, Quantity = 1 }) is BadRequestObjectResult &&
                beforeFailure == await Snapshot(db), "SQL Admin aggregate Add overflow leaves exact database snapshot");
        await using (var independent = new KDContext(options))
            Assert(await Admin(independent).UpdateOrderItem(new BookingOrderUpdateRequest { DetailId = small.Id, Quantity = 2 }) is BadRequestObjectResult &&
                beforeFailure == await Snapshot(db), "SQL Admin aggregate Update overflow leaves exact database snapshot");
        // A report may aggregate many valid int orders beyond int.MaxValue without wrapping SQL SUM.
        boundary = await db.tblOrder.SingleAsync(o => o.IdOrder == boundary.IdOrder);
        boundary.PaymentTime = DateTime.Now;
        order.PaymentTime = DateTime.Now;
        boundary.PaymentMethod = order.PaymentMethod = "Tiền mặt";
        boundary.TotalCost = boundary.TotalAmount;
        order.TotalCost = order.TotalAmount;
        boundary.IsPristineDraft = order.IsPristineDraft = false;
        await db.SaveChangesAsync();
        var report = await new RestaurantStatisticsService(db).TotalsAsync(db.tblBranch,
            new StatisticsPeriod(DateTime.Today, DateTime.Today.AddDays(1)), default);
        Assert(report.Revenue >= (decimal)int.MaxValue * 2,
            "SQL statistics translates decimal money sums and reports recorded cash beyond int.MaxValue");
        Console.WriteLine("Completed BO-01 SQL checks with actual int storage and late-failure rollback.");
    }
}
