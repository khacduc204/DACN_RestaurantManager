using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

internal static class OrderIdentityChecks
{
    private static int httpCount, sqlCount;
    private static void Assert(bool ok, string name, bool sql = false)
    {
        if (!ok) throw new Exception("BO023 FAILED: " + name);
        Console.WriteLine($"BO023 {(sql ? "SQL" : "HTTP")} PASS {(sql ? ++sqlCount : ++httpCount)}: {name}");
    }
    private static async Task<string> Rows<T>(KDContext db) where T : class => JsonSerializer.Serialize(
        (await db.Set<T>().AsNoTracking().ToListAsync()).Select(e => JsonSerializer.Serialize(db.Entry(e).Properties
            .OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue))).OrderBy(s => s));
    private static async Task<string> Snapshot(KDContext db) => string.Join("|", await Rows<tblBooking>(db), await Rows<tblOrder>(db),
        await Rows<tblOrder_detail>(db), await Rows<tblMomoPayment>(db), await Rows<tblMembershipCard>(db), await Rows<tblPointHistory>(db), await Rows<tblTable>(db));
    private static async Task<tblOrder_detail> Create(KDContext db, int menuId, string slot, int? customer = null, int amount = 80000)
    {
        var booking = new tblBooking { IdBranch = 1, IdCustomer = customer, isActive = true, IdStatus = 1, BookingDate = DateTime.Today, TimeSlot = slot };
        var order = new tblOrder { Booking = booking, IdCustomer = customer, OriginalAmount = 100000, TotalAmount = amount, OrderDate = DateTime.Now };
        var detail = new tblOrder_detail { Order = order, IdMenuItem = menuId, Quantity = 1, OriginalPrice = 100000, PriceSale = amount, Amount = amount };
        db.Add(detail); await db.SaveChangesAsync(); return detail;
    }
    private static bool Success(IActionResult result) => result is JsonResult json && JsonSerializer.SerializeToElement(json.Value)
        .TryGetProperty("success", out var success) && success.GetBoolean();
    private static BookingsController Admin(KDContext db) => new(db, NullLogger<BookingsController>.Instance, new NoNotifications(),
        new MomoSettlementService(db, Fixture.Gateway(), new MembershipService(db)))
        { ControllerContext = new ControllerContext { HttpContext = Fixture.CashierContext(1) }, Url = new TestUrlHelper() };

    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        var db = fixture.Db; db.ChangeTracker.Clear();
        // Production mapping excludes this pre-existing legacy table from migrations/EnsureCreated.
        // Materialize it only inside the in-memory test database so Details/History can load it.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "tblOrder_cancelled" (
                "Id" INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                "IdOrder" INTEGER NULL REFERENCES "tblOrder"("IdOrder"),
                "CancelledBy" INTEGER NULL REFERENCES "tblUser"("IdUser"),
                "Description" TEXT NULL, "CancellDate" TEXT NULL);
            """);
        var item = new tblMenuItem { IdCategory = 1, Title = "BO023 identity dish", Price = 100000, PriceSale = 80000,
            IsActive = true, CreatedDate = DateTime.Now, ModifiedDate = DateTime.Now };
        var otherCustomer = await db.tblCustomer.SingleOrDefaultAsync(c => c.IdUser == 2);
        if (otherCustomer == null)
        {
            otherCustomer = new tblCustomer { IdUser = 2, FullName = "BO023 other customer", IsActive = true };
            db.Add(otherCustomer);
        }
        db.Add(item); await db.SaveChangesAsync();
        var a = await Create(db, item.IdMenuItem, "BO023-A", 1);
        var b = await Create(db, item.IdMenuItem, "BO023-B", otherCustomer.IdCustomer, 70000);
        a.Order.Booking.Table = new tblTable { TableName = "BO023 single service", isActive = true,
            Area = new tblArea { IdBranch = 1, isActive = true } };
        var empty = new tblBooking { IdBranch = 1, IdStatus = 1, isActive = true, BookingDate = DateTime.Today, TimeSlot = "BO023-empty" };
        db.Add(empty); await db.SaveChangesAsync();
        // Deliberately ensure that BookingId and OrderId cannot accidentally be interchangeable.
        Assert(a.Order.IdOrder != a.Order.IdBooking && b.Order.IdOrder != b.Order.IdBooking, "fixture uses different Booking and Order identities");
        HttpClient Client() => new(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = new Uri(url) };
        using var admin = Client(); using var owner = Client(); using var other = Client(); using var guest = Client(); using var guest2 = Client();
        await admin.GetAsync("/__checks/login/3"); await owner.GetAsync("/__checks/login/1"); await other.GetAsync("/__checks/login/2");
        var tokenHtml = await admin.GetStringAsync("/Admin/Menu");
        var token = WebUtility.HtmlDecode(Regex.Match(tokenHtml, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        async Task<HttpResponseMessage> Post(string action, Dictionary<string, string> fields, HttpClient? client = null, bool csrf = true)
        {
            if (csrf) fields["__RequestVerificationToken"] = token;
            return await (client ?? admin).PostAsync("/Admin/Bookings/" + action, new FormUrlEncodedContent(fields));
        }
        Dictionary<string, string> Fields(tblOrder_detail d) => new() { ["BookingId"] = d.Order.IdBooking.ToString()!, ["OrderId"] = d.IdOrder.ToString(),
            ["DetailId"] = d.Id.ToString(), ["MenuItemId"] = item.IdMenuItem.ToString(), ["Quantity"] = "2", ["AmountGiven"] = "500000", ["PaymentMethod"] = "Tiền mặt" };
        foreach (var path in new[] { $"CurrentOrder?bookingId={a.Order.IdBooking}&orderId={a.IdOrder}", $"Invoice?orderId={a.IdOrder}",
            $"Details/{a.Order.IdBooking}?orderId={a.IdOrder}", $"CurrentOrder?orderId={a.IdOrder}" })
        {
            var before = await Snapshot(db);
            using var response = await admin.GetAsync("/Admin/Bookings/" + path);
            var html = await response.Content.ReadAsStringAsync();
            Assert(response.StatusCode == HttpStatusCode.OK && html.Contains($"data-selected-order-id=\"{a.IdOrder}\"") && before == await Snapshot(db), path + $": selected identity rendered and GET writes nothing (HTTP {(int)response.StatusCode})");
        }
        foreach (var path in new[] { $"CurrentOrder?bookingId={a.Order.IdBooking}&orderId={b.IdOrder}",
            $"Invoice?bookingId={a.Order.IdBooking}&orderId={b.IdOrder}", $"Details/{a.Order.IdBooking}?orderId={b.IdOrder}",
            "CurrentOrder?orderId=2147483647", "Invoice?orderId=2147483647", "CurrentOrder?orderId=bad", "Invoice?orderId=0" })
        {
            var before = await Snapshot(db); using var response = await admin.GetAsync("/Admin/Bookings/" + path);
            Assert((response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest) && before == await Snapshot(db), path + ": invalid identity rejected without writes");
        }
        foreach (var action in new[] { "AddMenuItem", "UpdateOrderItem", "CompleteOrder", "CheckIn" })
        {
            var fields = Fields(a); fields["OrderId"] = b.IdOrder.ToString();
            var before = await Snapshot(db); using var response = await Post(action, fields);
            Assert((response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict || !SuccessBody(await response.Content.ReadAsStringAsync())) && before == await Snapshot(db), action + ": cross-Booking identity cannot write");
        }
        foreach (var remove in new[] { false, true })
        {
            var fields = Fields(a); fields["DetailId"] = b.Id.ToString(); fields["Remove"] = remove.ToString();
            var before = await Snapshot(db); using var response = await Post("UpdateOrderItem", fields);
            Assert(response.StatusCode == HttpStatusCode.NotFound && before == await Snapshot(db), "foreign DetailId cannot update/remove another Order");
        }
        var otherOrderBefore = await Rows<tblMomoPayment>(db);
        using (var response = await Post("AddMenuItem", Fields(a))) Assert(SuccessBody(await response.Content.ReadAsStringAsync()), "explicit Add accepted");
        using (var response = await Post("UpdateOrderItem", Fields(a))) Assert(SuccessBody(await response.Content.ReadAsStringAsync()), "explicit Update accepted");
        var removeFields = Fields(a); removeFields["Remove"] = "true";
        using (var response = await Post("UpdateOrderItem", removeFields)) Assert(SuccessBody(await response.Content.ReadAsStringAsync()), "explicit Remove accepted");
        var ah = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == a.IdOrder);
        var bh = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == b.IdOrder);
        Assert(ah.TotalAmount == 160000 && ah.OriginalAmount == 200000 && bh.TotalAmount == 70000 && bh.OriginalAmount == 100000 &&
            (await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.Id == b.Id)).Amount == 70000 && otherOrderBefore == await Rows<tblMomoPayment>(db),
            "edit totals D/H/G scoped only to selected Order; other Order and MoMo unchanged");
        using (var response = await Post("CheckIn", Fields(a)))
        {
            var body = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
            Assert(response.IsSuccessStatusCode && body.GetProperty("success").GetBoolean() &&
                body.GetProperty("orderId").GetInt32() == a.IdOrder && body.GetProperty("currentOrderUrl").GetString()!.Contains("orderId=" + a.IdOrder),
                "matching explicit CheckIn reuses Order and returns concrete CurrentOrder URL");
        }
        var checkedIn = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == a.IdOrder);
        Assert(checkedIn.TimeIn.HasValue && await db.tblOrder.CountAsync(o => o.IdBooking == a.Order.IdBooking) == 1,
            "explicit CheckIn keeps exactly one Order and records service start");
        foreach (var client in new[] { guest, owner })
        {
            var before = await Snapshot(db);
            foreach (var path in new[] { $"CurrentOrder?orderId={b.IdOrder}", $"Invoice?orderId={b.IdOrder}", $"Details/{b.Order.IdBooking}?orderId={b.IdOrder}" })
                Assert((await client.GetAsync("/Admin/Bookings/" + path)).StatusCode == HttpStatusCode.Redirect, "anonymous/Customer cannot bypass admin read permission with OrderId");
            foreach (var action in new[] { "AddMenuItem", "UpdateOrderItem", "CompleteOrder" })
            {
                using var response = await Post(action, Fields(b), client);
                Assert(response.StatusCode == HttpStatusCode.Redirect, "anonymous/Customer cannot bypass admin " + action);
            }
            Assert(before == await Snapshot(db), "unauthorized reads and writes preserve all business snapshots");
        }
        Assert((await owner.GetAsync("/Cart/Checkout/" + a.IdOrder)).StatusCode == HttpStatusCode.OK &&
            (await owner.GetAsync("/Cart/Checkout/" + b.IdOrder)).StatusCode == HttpStatusCode.NotFound &&
            (await other.GetAsync("/Cart/Checkout/" + a.IdOrder)).StatusCode == HttpStatusCode.NotFound &&
            (await other.GetAsync("/Cart/Checkout/" + b.IdOrder)).StatusCode == HttpStatusCode.OK, "two Customers retain per-Order Checkout ownership");
        Assert((await guest.GetAsync("/Cart/Checkout/" + a.IdOrder)).StatusCode == HttpStatusCode.NotFound &&
            (await guest2.GetAsync("/Cart/Checkout/" + a.IdOrder)).StatusCode == HttpStatusCode.NotFound, "two unrelated guest sessions cannot view Customer Order");
        foreach (var action in new[] { "AddMenuItem", "UpdateOrderItem", "CompleteOrder" })
        {
            var before = await Snapshot(db);
            using var get = await admin.GetAsync("/Admin/Bookings/" + action + "?OrderId=" + b.IdOrder);
            using var post = await Post(action, Fields(b), csrf: false);
            Assert(get.StatusCode == HttpStatusCode.MethodNotAllowed && post.StatusCode == HttpStatusCode.BadRequest && before == await Snapshot(db), action + ": POST/token remain mandatory");
        }
        var permission = await db.tblRolePermission.SingleAsync(p => p.IdRole == 2 && p.PermissionKey == PermissionKeys.BookingManagement);
        permission.IsAllowed = false; await db.SaveChangesAsync(); var deniedBefore = await Snapshot(db);
        Assert((await admin.GetAsync($"/Admin/Bookings/CurrentOrder?orderId={b.IdOrder}")).StatusCode == HttpStatusCode.Redirect, "denied BookingManagement blocks explicit read");
        using (var denied = await Post("AddMenuItem", Fields(b))) Assert(denied.StatusCode == HttpStatusCode.Redirect && deniedBefore == await Snapshot(db), "denied BookingManagement blocks explicit write");
        permission.IsAllowed = true; await db.SaveChangesAsync();
        foreach (var state in new[] { MomoPaymentState.Pending, MomoPaymentState.PaymentReceived, MomoPaymentState.NeedsReview })
        {
            var blocked = await Create(db, item.IdMenuItem, "BO023-locked");
            db.Add(new tblMomoPayment { IdOrder = blocked.IdOrder, PartnerCode = "test-partner", RequestId = Guid.NewGuid().ToString("N"), MomoOrderId = Guid.NewGuid().ToString("N"),
                OrderInfo = "Test", OrderTotal = 80000, Amount = 80000, State = state });
            await db.SaveChangesAsync(); var before = await Snapshot(db);
            using var response = await Post("AddMenuItem", Fields(blocked));
            Assert(response.StatusCode == HttpStatusCode.Conflict && before == await Snapshot(db), state + ": explicit ID does not weaken BO02 guard");
        }
        var legacy = await Create(db, item.IdMenuItem, "BO023-null"); legacy.OriginalPrice = null; await db.SaveChangesAsync();
        var legacyBefore = await Snapshot(db); using (var response = await Post("CompleteOrder", Fields(legacy)))
            Assert(!SuccessBody(await response.Content.ReadAsStringAsync()) && legacyBefore == await Snapshot(db), "explicit cash cannot bypass BO03 NULL snapshot invariant");
        var paid = await Create(db, item.IdMenuItem, "BO023-paid"); paid.Order.PaymentTime = new DateTime(2026, 1, 1); paid.Order.PaymentMethod = "Ví MoMo";
        await db.SaveChangesAsync(); var paidBefore = await Snapshot(db);
        using (var response = await Post("AddMenuItem", Fields(paid))) Assert(response.StatusCode == HttpStatusCode.Conflict && paidBefore == await Snapshot(db), "paid Order remains immutable through explicit ID");
        using (var response = await Post("CompleteOrder", Fields(paid))) Assert(response.StatusCode == HttpStatusCode.Conflict &&
            paidBefore == await Snapshot(db), "legacy payment route rejects prepaid Order without a matching receipt");
        var afterPaid = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == paid.IdOrder);
        Assert(!afterPaid.TimeOut.HasValue && afterPaid.PaymentTime == paid.Order.PaymentTime && afterPaid.PaymentMethod == "Ví MoMo", "legacy payment route preserves original payment identity and time");
        // Ambiguity is deliberately corrupt fixture data, not support for multi-order service.
        var multi = await Create(db, item.IdMenuItem, "BO023-multi");
        multi.Order.Booking.Table = new tblTable { TableName = "BO023 ambiguous service", isActive = true,
            Area = new tblArea { IdBranch = 1, isActive = true } };
        // The prior money suites intentionally leave invalid/overflow orders on today's date.
        // Scope this list test to its own date rather than weakening money validation or fixtures.
        multi.Order.Booking.BookingDate = DateTime.Today.AddDays(31);
        var second = new tblOrder { IdBooking = multi.Order.IdBooking, OrderDate = DateTime.Now, TotalAmount = 12345, OriginalAmount = 12345 };
        db.Add(new tblOrder_detail { Order = second, IdMenuItem = item.IdMenuItem, Quantity = 1, PriceSale = 12345, OriginalPrice = 12345, Amount = 12345 }); await db.SaveChangesAsync();
        var multiBefore = await Snapshot(db);
        foreach (var path in new[] { $"CurrentOrder?bookingId={multi.Order.IdBooking}", $"Invoice?bookingId={multi.Order.IdBooking}", $"Details/{multi.Order.IdBooking}" })
            Assert((await admin.GetAsync("/Admin/Bookings/" + path)).StatusCode == HttpStatusCode.Conflict && multiBefore == await Snapshot(db), path + ": legacy ambiguity fails closed");
        foreach (var action in new[] { "AddMenuItem", "UpdateOrderItem", "CompleteOrder", "CheckIn" })
        {
            using var response = await Post(action, Fields(multi));
            Assert(response.StatusCode == HttpStatusCode.Conflict && multiBefore == await Snapshot(db), action + ": explicit ID does not enable multi-order workflow");
        }
        foreach (var path in new[] { $"CurrentOrder?bookingId={multi.Order.IdBooking}&orderId={second.IdOrder}", $"Invoice?orderId={second.IdOrder}", $"Details/{multi.Order.IdBooking}?orderId={second.IdOrder}" })
        {
            using var response = await admin.GetAsync("/Admin/Bookings/" + path); var html = await response.Content.ReadAsStringAsync();
            Assert(response.StatusCode == HttpStatusCode.OK && html.Contains($"data-selected-order-id=\"{second.IdOrder}\"") &&
                !html.Contains($"data-detail-id=\"{multi.Id}\"") && multiBefore == await Snapshot(db), path + ": explicit read selects one Order without merging or mutation");
            var goodsText = Regex.Match(WebUtility.HtmlDecode(html), "<dd[^>]*data-order-total-target[^>]*>([^<]*)</dd>").Groups[1].Value;
            Assert(Regex.Replace(goodsText, "[^0-9]", "") == "12345", path + ": displayed goods are selected Order only, never Booking aggregate");
        }
        var indexPath = $"/Admin/Bookings?statusId=1&date={multi.Order.Booking.BookingDate:yyyy-MM-dd}";
        foreach (var path in new[] { "/Admin/Book", "/Admin/Book/History", indexPath, "/Admin/Bookings/History" })
        {
            using var response = await admin.GetAsync(path); var html = await response.Content.ReadAsStringAsync();
            Assert(response.StatusCode == HttpStatusCode.OK && multiBefore == await Snapshot(db), path + ": list projection remains read only");
            if (path == "/Admin/Book" || path == indexPath) Assert(html.Contains("data-order-identity=\"ambiguous\""), path + ": ambiguous Booking visibly has no selected financial Order");
        }
        Assert((await admin.GetAsync($"/Admin/Bookings/CurrentOrder?bookingId={empty.IdBooking}")).StatusCode == HttpStatusCode.OK &&
            (await admin.GetAsync($"/Admin/Bookings/Invoice?bookingId={empty.IdBooking}")).StatusCode == HttpStatusCode.NotFound && multiBefore == await Snapshot(db), "Booking without Order is readable but has no invented invoice");
        var helper = OrderSummaryHelper.FromBooking(multi.Order.Booking);
        Assert(helper.OrderId == null && !helper.HasKnownTotal, "summary never infers first/latest from Booking collection");
        var initialCount = await db.tblOrder.CountAsync();
        using (var response = await Post("AddMenuItem", new() { ["BookingId"] = empty.IdBooking.ToString(), ["MenuItemId"] = item.IdMenuItem.ToString(), ["Quantity"] = "1" }))
        {
            var body = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
            var orderId = body.GetProperty("orderId").GetInt32();
            Assert(body.GetProperty("success").GetBoolean() && await db.tblOrder.CountAsync() == initialCount + 1 &&
                await db.tblOrder.CountAsync(o => o.IdBooking == empty.IdBooking) == 1, "legacy zero-Order Add creates only initial Order and exposes its ID");
            var html = await admin.GetStringAsync($"/Admin/Bookings/CurrentOrder?bookingId={empty.IdBooking}&orderId={orderId}");
            Assert(Regex.IsMatch(html, $"name=\"OrderId\" value=\"{orderId}\"") && html.Contains("formData.append('OrderId'"),
                "new initial Order is carried into forms and AJAX after reload");
        }
        Console.WriteLine($"Completed {httpCount} BO023 HTTP assertions; failures=0, skips=0.");
    }
    private static bool SuccessBody(string body)
    {
        using var json = JsonDocument.Parse(body);
        return json.RootElement.TryGetProperty("success", out var success) && success.GetBoolean();
    }

    public static async Task RunSqlAsync(DbContextOptions<KDContext> options)
    {
        await using var db = new KDContext(options);
        db.Add(new tblBooking_status { StatusName = "Waiting" }); await db.SaveChangesAsync();
        var category = new tblMenuCategory { Title = "BO023 SQL" };
        var item = new tblMenuItem { Category = category, Title = "BO023 SQL dish", IsActive = true, Price = 100000, PriceSale = 80000 };
        db.Add(item); await db.SaveChangesAsync();
        var a = await Create(db, item.IdMenuItem, "A"); var b = await Create(db, item.IdMenuItem, "B");
        var before = await Snapshot(db);
        await using (var independent = new KDContext(options))
        {
            Assert(await Admin(independent).AddMenuItem(new() { BookingId = a.Order.IdBooking!.Value, OrderId = b.IdOrder, MenuItemId = item.IdMenuItem }) is NotFoundObjectResult && before == await Snapshot(db), "SQL mismatched Booking/Order cannot add", true);
            Assert(await Admin(independent).UpdateOrderItem(new() { BookingId = a.Order.IdBooking, OrderId = a.IdOrder, DetailId = b.Id, Quantity = 2 }) is NotFoundObjectResult && before == await Snapshot(db), "SQL foreign detail cannot update", true);
            Assert(await Admin(independent).CompleteOrder(new() { BookingId = a.Order.IdBooking!.Value, OrderId = b.IdOrder, PaymentMethod = "Tiền mặt", AmountGiven = 100000 }) is NotFoundObjectResult && before == await Snapshot(db), "SQL mismatched Order cannot settle", true);
            Assert(Success(await Admin(independent).AddMenuItem(new() { BookingId = a.Order.IdBooking!.Value, OrderId = a.IdOrder, MenuItemId = item.IdMenuItem })), "SQL explicit Add executes real guard/transaction", true);
        }
        var header = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == a.IdOrder);
        Assert(header.TotalAmount == 160000 && header.OriginalAmount == 200000 && (await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == b.IdOrder)).TotalAmount == 80000,
            "SQL explicit edit preserves selected D/H/G and isolates other Order", true);
        db.Add(new tblOrder { IdBooking = a.Order.IdBooking, OrderDate = DateTime.Now }); await db.SaveChangesAsync(); before = await Snapshot(db);
        await using (var independent = new KDContext(options))
        {
            Assert(await Admin(independent).CurrentOrder(a.Order.IdBooking) is ConflictObjectResult && before == await Snapshot(db), "SQL legacy multi-Order read fails closed", true);
            Assert(await Admin(independent).AddMenuItem(new() { BookingId = a.Order.IdBooking!.Value, OrderId = a.IdOrder, MenuItemId = item.IdMenuItem }) is ConflictObjectResult && before == await Snapshot(db), "SQL explicit ID preserves cardinality guard", true);
        }
        Console.WriteLine($"Completed {sqlCount} BO023 SQL assertions; failures=0, skips=0.");
    }
}
