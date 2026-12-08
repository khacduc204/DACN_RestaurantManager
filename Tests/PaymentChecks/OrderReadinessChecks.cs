using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using Microsoft.EntityFrameworkCore;

internal static class OrderReadinessChecks
{
    private static int count;
    private static void Assert(bool ok, string name)
    {
        if (!ok) throw new Exception("BO0231 FAILED: " + name);
        Console.WriteLine($"BO0231 HTTP PASS {++count}: {name}");
    }
    private static async Task<string> Rows<T>(KDContext db) where T : class => JsonSerializer.Serialize(
        (await db.Set<T>().AsNoTracking().ToListAsync()).Select(e => JsonSerializer.Serialize(db.Entry(e).Properties
            .OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue))).OrderBy(s => s));
    private static async Task<string> Financial(KDContext db) => string.Join("|", await Rows<tblOrder>(db), await Rows<tblOrder_detail>(db),
        await Rows<tblMomoPayment>(db), await Rows<tblMembershipCard>(db), await Rows<tblPointHistory>(db));
    private static async Task<string> Snapshot(KDContext db) => string.Join("|", await Financial(db), await Rows<tblBooking>(db),
        await Rows<tblTable>(db), await Rows<tblOrder_cancelled>(db));
    private static bool Success(string body) => JsonSerializer.Deserialize<JsonElement>(body).GetProperty("success").GetBoolean();
    private static string Digits(string text) => Regex.Replace(WebUtility.HtmlDecode(text), "[^0-9]", "");

    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        // The preceding identity suite supplies the excluded legacy cancellation table in SQLite.
        var db = fixture.Db; db.ChangeTracker.Clear();
        var date = DateTime.Today.AddDays(62);
        var area = new tblArea { AreaName = "BO0231 area", IdBranch = 1, isActive = true };
        var item = new tblMenuItem { IdCategory = 1, Title = "BO0231 dish", Price = 10, PriceSale = 0, IsActive = true,
            CreatedDate = DateTime.Now, ModifiedDate = DateTime.Now };
        db.AddRange(item, area); await db.SaveChangesAsync();
        async Task<tblBooking> Booking(string label, int orders, DateTime? day = null)
        {
            var b = new tblBooking { isActive = true, IdStatus = 1, IdBranch = 1, BookingDate = day ?? date,
                TimeSlot = label, Table = new tblTable { TableName = label, isActive = true, IdArea = area.IdArea } };
            db.Add(b);
            for (var i = 0; i < orders; i++)
            {
                var o = new tblOrder { Booking = b, OrderDate = DateTime.Today.AddMinutes(i), TotalAmount = 10, OriginalAmount = 10 };
                db.Add(new tblOrder_detail { Order = o, IdMenuItem = item.IdMenuItem, Quantity = 1, PriceSale = 10, OriginalPrice = 10, Amount = 10 });
            }
            await db.SaveChangesAsync(); return b;
        }
        using var admin = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = new Uri(url) };
        await admin.GetAsync("/__checks/login/3");
        var tokenHtml = await admin.GetStringAsync("/Admin/Menu");
        var token = WebUtility.HtmlDecode(Regex.Match(tokenHtml, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        async Task<HttpResponseMessage> Post(string action, Dictionary<string, string> fields)
        {
            fields["__RequestVerificationToken"] = token;
            return await admin.PostAsync("/Admin/Bookings/" + action, new FormUrlEncodedContent(fields));
        }
        Dictionary<string, string> Payment(tblBooking b) => new() { ["BookingId"] = b.IdBooking.ToString(), ["PaymentMethod"] = "Tiền mặt", ["AmountGiven"] = "0" };

        // Each column/line fits SQL int; the read-only projection must also show historical D > int.MaxValue.
        var large = await Booking("BO0231-large", 1);
        var largeOrder = large.tblOrder.Single(); var largeLine = largeOrder.tblOrder_detail.Single();
        largeOrder.TotalAmount = largeOrder.OriginalAmount = int.MaxValue;
        largeLine.Amount = int.MaxValue; largeLine.PriceSale = largeLine.OriginalPrice = int.MaxValue;
        db.Add(new tblOrder_detail { Order = largeOrder, IdMenuItem = item.IdMenuItem, Quantity = 1, Amount = 1, PriceSale = 1, OriginalPrice = 1 });
        var boundary = await Booking("BO0231-boundary", 1);
        boundary.tblOrder.Single().TotalAmount = boundary.tblOrder.Single().OriginalAmount = int.MaxValue;
        var boundaryLine = boundary.tblOrder.Single().tblOrder_detail.Single();
        boundaryLine.Amount = int.MaxValue; boundaryLine.PriceSale = boundaryLine.OriginalPrice = int.MaxValue;
        var normal = await Booking("BO0231-normal", 1);
        await Booking("BO0231-empty-card", 0);
        var multiOrderCard = await Booking("BO0231-ambiguous-card", 2);
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var before = await Snapshot(db);
        using (var response = await admin.GetAsync($"/Admin/Bookings?date={date:yyyy-MM-dd}&statusId=1"))
        {
            var html = await response.Content.ReadAsStringAsync();
            Assert(response.StatusCode == HttpStatusCode.OK && before == await Snapshot(db), "Index renders overflow fixture through production Razor without DB writes");
            var cards = Regex.Matches(html, "Tổng tạm tính\\s*<strong>(.*?)</strong>", RegexOptions.Singleline)
                .Select(m => Digits(m.Groups[1].Value)).ToList();
            Assert(cards.Contains("2147483648"), "single Booking detail subtotal int.MaxValue+1 is displayed exactly as long");
            Assert(cards.Contains("2147483647") && cards.Contains("10") && cards.Count == 3, "boundary/normal totals unchanged; zero/multiple Order cards do not invent an invoice subtotal");
            var total = Regex.Match(html, "gradient-emerald.*?class=\"status-value\">(.*?)</div>", RegexOptions.Singleline).Groups[1].Value;
            Assert(Digits(total) == "4294967305", "grand total uses long from the first addition and excludes ambiguous Booking orders");
            Assert(html.Contains("""data-order-identity="ambiguous""") &&
                multiOrderCard.tblOrder.All(order => html.Contains($"Đơn #{order.IdOrder}")),
                "multi-Order card offers an explicit link per Order");
            Assert(html.Contains($"data-order-id=\"{largeOrder.IdOrder}\""), "large display amount does not replace Order identity in callers");
        }
        var oversizedPayment = Payment(large); oversizedPayment["OrderId"] = largeOrder.IdOrder.ToString(); oversizedPayment["AmountGiven"] = int.MaxValue.ToString();
        using (var response = await Post("CompleteOrder", oversizedPayment))
            Assert(!Success(await response.Content.ReadAsStringAsync()) && before == await Snapshot(db), "long display does not relax per-Order storage/payment invariant or repair header");
        // Revisit the unfiltered negative-money fixtures that produced the original BO-02.3 HTTP500.
        using (var response = await admin.GetAsync($"/Admin/Bookings?date={DateTime.Today:yyyy-MM-dd}&statusId=1"))
            Assert(response.StatusCode == HttpStatusCode.OK && before == await Snapshot(db), "today's complete prior money fixtures now render without the former int-total HTTP500");

        var matrix = new List<tblBooking>();
        for (var n = 0; n <= 2; n++) matrix.Add(await Booking("BO0231-adapter-" + n, n, date.AddDays(1)));
        foreach (var b in matrix)
        {
            var orders = await db.tblOrder.AsNoTracking().Where(o => o.IdBooking == b.IdBooking).OrderBy(o => o.IdOrder).ToListAsync();
            var n = orders.Count;
            before = await Snapshot(db);
            try
            {
                var resolved = await BookingOrderIdentity.ResolveAsync(db, b.IdBooking, null);
                Assert(n < 2 && resolved == (n == 1 ? orders[0].IdOrder : (int?)null), $"production resolver handles {n} Order without implicit selection");
            }
            catch (BookingOrderIdentityException ex) { Assert(n == 2 && ex.Ambiguous, "production resolver clearly rejects many Orders"); }
            foreach (var action in new[] { "CurrentOrder?bookingId=", "Invoice?bookingId=", "Details/" })
            {
                using var response = await admin.GetAsync("/Admin/Bookings/" + action + b.IdBooking);
                var expected = n == 2 ? HttpStatusCode.Conflict : n == 0 && action.StartsWith("Invoice") ? HttpStatusCode.NotFound : HttpStatusCode.OK;
                var body = await response.Content.ReadAsStringAsync();
                Assert(response.StatusCode == expected && before == await Snapshot(db), $"legacy {action} with {n} Order has controlled response and no writes");
                if (n == 1) Assert(body.Contains($"data-selected-order-id=\"{orders[0].IdOrder}\""), action + ": unique legacy Order is the rendered Order");
            }
            using (var response = await Post("CompleteOrder", Payment(b)))
                Assert((n != 2 || response.StatusCode == HttpStatusCode.Conflict) && !Success(await response.Content.ReadAsStringAsync()) && before == await Snapshot(db),
                    $"legacy CompleteOrder with {n} Order refuses missing/ambiguous invoice or insufficient cash without writes");
            if (n > 0)
            {
                var detail = await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.IdOrder == orders[0].IdOrder);
                using var response = await Post("UpdateOrderItem", new() { ["DetailId"] = detail.Id.ToString(), ["Quantity"] = "2" });
                if (n == 2) Assert(response.StatusCode == HttpStatusCode.Conflict && before == await Snapshot(db), "Detail-only legacy Update cannot choose an Order from multi-order Booking");
                else Assert(Success(await response.Content.ReadAsStringAsync()) &&
                    (await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == detail.IdOrder)).TotalAmount == 20, "Detail-only legacy Update identifies unique Order and preserves D/H/G writer");
            }
            before = await Snapshot(db);
            using (var response = await Post("CheckIn", new() { ["BookingId"] = b.IdBooking.ToString() }))
            {
                if (n == 2) Assert(response.StatusCode == HttpStatusCode.Conflict && before == await Snapshot(db), "Booking-only CheckIn rejects many Orders without updating either");
                else Assert(Success(await response.Content.ReadAsStringAsync()) && await db.tblOrder.CountAsync(o => o.IdBooking == b.IdBooking) == 1,
                    $"Booking-only CheckIn {n} Order preserves initial creation/reuse policy");
            }
        }
        var target = matrix[1]; var foreign = matrix[2].tblOrder.OrderBy(o => o.IdOrder).Last();
        foreach (var action in new[] { "CurrentOrder", "Invoice", "Details" })
        {
            before = await Snapshot(db);
            var path = action == "Details" ? $"Details/{target.IdBooking}?orderId={foreign.IdOrder}" : $"{action}?bookingId={target.IdBooking}&orderId={foreign.IdOrder}";
            using var response = await admin.GetAsync("/Admin/Bookings/" + path);
            Assert(response.StatusCode == HttpStatusCode.NotFound && before == await Snapshot(db), action + ": foreign OrderId cannot override BookingId");
        }
        foreach (var action in new[] { "AddMenuItem", "UpdateOrderItem", "CompleteOrder", "CheckIn" })
        {
            before = await Snapshot(db);
            var detail = await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.IdOrder == target.tblOrder.Single().IdOrder);
            var fields = Payment(target); fields["OrderId"] = foreign.IdOrder.ToString(); fields["DetailId"] = detail.Id.ToString();
            fields["MenuItemId"] = item.IdMenuItem.ToString(); fields["Quantity"] = "1";
            using var response = await Post(action, fields);
            Assert(response.StatusCode == HttpStatusCode.NotFound && before == await Snapshot(db), action + ": foreign OrderId rejected before changes");
        }
        // Transfers preserve Order history. Cancellation rejects unresolved Orders.
        for (var n = 0; n <= 2; n++)
        {
            var b = await Booking("BO0231-policy-" + n, n, date.AddDays(2));
            var orders = b.tblOrder.OrderBy(o => o.IdOrder).ToList();
            if (orders.Count > 0) { orders[0].PaymentTime = DateTime.Today.AddDays(1); orders[0].PaymentMethod = "Ví MoMo"; }
            var table = new tblTable { TableName = "BO0231 transfer-" + n, isActive = true, IdArea = area.IdArea };
            db.Add(table); await db.SaveChangesAsync();
            var financial = await Financial(db);
            using (var response = await Post("AssignTable", new() { ["BookingId"] = b.IdBooking.ToString(), ["TableId"] = table.IdTable.ToString() }))
                Assert(Success(await response.Content.ReadAsStringAsync()) && financial == await Financial(db) &&
                    (await db.tblBooking.AsNoTracking().SingleAsync(x => x.IdBooking == b.IdBooking)).IdTable == table.IdTable,
                    $"AssignTable with {n} Order changes Booking/table only; historical financial Orders stay unchanged");
            var beforeCancel = await Snapshot(db);
            var previousHistory = await Rows<tblOrder_cancelled>(db);
            using (var response = await Post("Cancel", new() { ["BookingId"] = b.IdBooking.ToString(), ["Reason"] = "Isolated policy observation" }))
                Assert(n == 0
                    ? Success(await response.Content.ReadAsStringAsync()) && financial == await Financial(db)
                    : response.StatusCode == HttpStatusCode.Conflict && beforeCancel == await Snapshot(db),
                    $"Cancel with {n} Order enforces policy and preserves financial rows");
            Assert(await db.BookingCancellations.AnyAsync(c => c.BookingId == b.IdBooking) == (n == 0) &&
                previousHistory == await Rows<tblOrder_cancelled>(db), $"Cancel {n} Order never writes Order cancellation history");
        }
        Console.WriteLine($"Completed {count} BO0231 HTTP assertions; failures=0, skips=0.");
    }
}
