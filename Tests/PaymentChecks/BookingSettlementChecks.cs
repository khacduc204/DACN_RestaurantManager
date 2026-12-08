using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal static class BookingSettlementChecks
{
    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        using (var model = new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer().Options))
        {
            var sql = model.GetService<IMigrator>().GenerateScript("20261119220000_AddBookingCancellation",
                "20261119230000_AddBookingServiceFinish");
            Require(!model.Database.HasPendingModelChanges() &&
                sql.Contains("[ServiceEndedAtUtc] datetime2 NULL") && sql.Contains("[FinishedByUserId] int NULL") &&
                model.Database.GetDbConnection().State == System.Data.ConnectionState.Closed,
                "SQL Server migration and snapshot agree without connecting");
        }

        var db = fixture.Db;
        db.ChangeTracker.Clear();
        var active = await db.tblTable_status.SingleAsync(s => s.StatusName == "\u0110ang ph\u1ee5c v\u1ee5");
        var free = await db.tblTable_status.SingleAsync(s => s.StatusName == "B\u00e0n tr\u1ed1ng");
        var otherBranch = new tblBranch { BranchName = "Settle other branch", IsActive = true };
        var area = new tblArea { IdBranch = 1, isActive = true };
        var otherArea = new tblArea { Branch = otherBranch, isActive = true };
        db.AddRange(area, otherArea);
        await db.SaveChangesAsync();
        var menuId = await db.tblMenuItem.Select(m => m.IdMenuItem).FirstAsync();
        var date = DateTime.Today.AddDays(105);
        var clock = DateTime.Now.AddHours(-1);

        tblBooking Booking(int status = 2, int? branchId = null, tblArea? tableArea = null)
        {
            var booking = new tblBooking { IdBranch = branchId ?? 1, IdCustomer = 1, IdStatus = status, isActive = true,
                BookingDate = date, Table = new tblTable { Area = tableArea ?? area, Status = active, isActive = true } };
            db.Add(booking);
            return booking;
        }
        tblOrder Order(tblBooking booking, bool paid = false)
        {
            var order = new tblOrder { Booking = booking, IdCustomer = 1, OrderDate = date, TimeIn = clock,
                TotalAmount = 100000, OriginalAmount = 100000, TotalCost = paid ? 100000 : null,
                PaymentTime = paid ? clock.AddMinutes(20) : null, PaymentMethod = paid ? "Ti\u1ec1n m\u1eb7t" : null };
            db.Add(new tblOrder_detail { Order = order, IdMenuItem = menuId, Quantity = 1, PriceSale = 100000,
                OriginalPrice = 100000, Amount = 100000 });
            return order;
        }
        tblMomoPayment Receipt(tblOrder order, MomoPaymentState state)
        {
            var key = Guid.NewGuid().ToString("N");
            var payment = new tblMomoPayment { Order = order, MomoOrderId = key, RequestId = key,
                PartnerCode = "test-partner", OrderInfo = "Finish fixture", OrderTotal = 100000, Amount = 100000,
                PaymentMethod = "V\u00ed MoMo", State = state,
                TransId = state is MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview ? 8500000000L + (int)state : null };
            db.Add(payment);
            return payment;
        }

        var booking = Booking(); var a = Order(booking); var b = Order(booking, paid: true);
        var withOpen = Booking(); Order(withOpen, paid: true); var remaining = Order(withOpen);
        var pending = Booking(); var pendingOrder = Order(pending); Receipt(pendingOrder, MomoPaymentState.Pending);
        var received = Booking(); var receivedOrder = Order(received); Receipt(receivedOrder, MomoPaymentState.PaymentReceived);
        var review = Booking(); var reviewOrder = Order(review); Receipt(reviewOrder, MomoPaymentState.NeedsReview);
        var unknown = Booking(); var unknownOrder = Order(unknown, paid: true); unknownOrder.PaymentMethod = "legacy unknown";
        var partialCash = Booking(); var partialCashOrder = Order(partialCash); partialCashOrder.TotalCost = 100000;
        var foreign = Booking(branchId: otherBranch.IdBranch, tableArea: otherArea);
        var foreignOrder = Order(foreign);
        var inconsistent = Booking(tableArea: otherArea); Order(inconsistent, paid: true);
        var reserved = Booking(status: 1); Order(reserved, paid: true);
        var competingCash = Booking(); var cashOrder = Order(competingCash);
        var competingFinish = Booking(); Order(competingFinish, paid: true);
        var cashFinish = Booking(); var cashFinishOrder = Order(cashFinish);
        var momoFinish = Booking(); var momoOrder = Order(momoFinish); var momo = Receipt(momoOrder, MomoPaymentState.Pending);
        var shared = Booking(); Order(shared, paid: true);
        db.Add(new tblBooking { IdBranch = 1, Table = shared.Table, IdStatus = 1, isActive = true, BookingDate = date.AddDays(1) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using var employee = Client(url);
        using var colleague = Client(url);
        using var guest = Client(url);
        var csrf = await SignInAsync(employee, 3);
        var otherCsrf = await SignInAsync(colleague, 93);
        async Task<string> FinancialAsync() => string.Join("|", await Rows<tblOrder>(db), await Rows<tblOrder_detail>(db),
            await Rows<tblMomoPayment>(db), await Rows<tblPointHistory>(db), await Rows<tblMembershipCard>(db));
        async Task<string> ServiceAsync() => string.Join("|", await Rows<tblBooking>(db), await Rows<tblTable>(db));
        async Task<string> SnapshotAsync() => string.Join("|", await FinancialAsync(), await ServiceAsync());

        Task<(HttpStatusCode Status, bool Success)> Settle(tblBooking resource, tblOrder order) =>
            PostAsync(employee, csrf, "SettleOrder", resource.IdBooking, order.IdOrder);
        Task<(HttpStatusCode Status, bool Success)> Finish(tblBooking resource) =>
            PostAsync(employee, csrf, "FinishBooking", resource.IdBooking);
        async Task Reject(Func<Task<(HttpStatusCode Status, bool Success)>> request, HttpStatusCode status, string name)
        {
            var before = await SnapshotAsync();
            Require(await request() == (status, false) && before == await SnapshotAsync(), name);
        }

        var serviceBefore = await ServiceAsync();
        var orderBefore = await Rows<tblOrder>(db, o => o.IdOrder == b.IdOrder);
        Require(await Settle(booking, a) == (HttpStatusCode.OK, true) && serviceBefore == await ServiceAsync() &&
            await Rows<tblOrder>(db, o => o.IdOrder == b.IdOrder) == orderBefore &&
            await db.tblOrder.AnyAsync(o => o.IdOrder == a.IdOrder && o.PaymentTime != null && o.TimeIn == clock && o.TimeOut == null),
            "settling A leaves Booking, table, clock and Order B intact");
        var paidBeforeReplay = await SnapshotAsync();
        Require(await Settle(booking, a) == (HttpStatusCode.OK, true) &&
            await db.tblPointHistory.CountAsync(h => h.ReferenceId == a.IdOrder && h.ChangeType == "Earn") == 1 &&
            await SnapshotAsync() == paidBeforeReplay, "Paid replay preserves all data and loyalty is credited once");
        await Reject(() => Settle(booking, foreignOrder), HttpStatusCode.NotFound, "Order cannot be settled under the wrong Booking");
        await Reject(() => Settle(foreign, foreignOrder), HttpStatusCode.Forbidden, "out-of-branch cashier denied");
        await Reject(() => Finish(foreign), HttpStatusCode.Forbidden, "out-of-branch finish denied");
        await Reject(() => PostAsync(employee, csrf, "CompleteOrder", booking.IdBooking, a.IdOrder), HttpStatusCode.Conflict,
            "legacy payment adapter rejects a Booking with multiple Orders");
        await Reject(() => Finish(withOpen), HttpStatusCode.Conflict, "Paid A with Open B blocks finish");
        foreach (var (resource, order, label) in new[] { (pending, pendingOrder, "Pending"),
            (received, receivedOrder, "PaymentReceived"), (review, reviewOrder, "NeedsReview") })
        {
            await Reject(() => Settle(resource, order), HttpStatusCode.Conflict, label + " blocks manual settlement");
            await Reject(() => Finish(resource), HttpStatusCode.Conflict, label + " blocks finish");
        }
        await Reject(() => Finish(unknown), HttpStatusCode.Conflict, "unverified paid evidence blocks finish");
        await Reject(() => Settle(partialCash, partialCashOrder), HttpStatusCode.Conflict,
            "partial legacy cash evidence cannot be charged again");
        await Reject(() => Finish(reserved), HttpStatusCode.Conflict, "Reserved cannot finish");
        await Reject(() => Finish(inconsistent), HttpStatusCode.Conflict, "table from a different branch blocks finish");
        var unavailable = await SnapshotAsync();
        using (var anonymous = await guest.PostAsync("/Admin/Bookings/FinishBooking",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["bookingId"] = booking.IdBooking.ToString() })))
            Require(anonymous.StatusCode == HttpStatusCode.Redirect && unavailable == await SnapshotAsync(), "anonymous finish performs no write");

        Require(await Settle(withOpen, remaining) == (HttpStatusCode.OK, true), "explicit settlement pays B independently");
        var beforeFinish = await FinancialAsync();
        Require(await Finish(booking) == (HttpStatusCode.OK, true) && beforeFinish == await FinancialAsync() &&
            await db.tblBooking.AnyAsync(x => x.IdBooking == booking.IdBooking && !x.isActive && x.IdStatus == 4 &&
                x.ServiceEndedAtUtc != null && x.FinishedByUserId == 3) &&
            await db.tblTables.AnyAsync(t => t.IdTable == booking.IdTable && t.IdStatus == free.IdStatus),
            "finish releases table, records Booking clock/actor, and preserves Orders/payments");
        await Reject(() => Finish(booking), HttpStatusCode.Conflict, "Finished cannot be finished again");
        Require(await Finish(shared) == (HttpStatusCode.OK, true) &&
            await db.tblTables.AnyAsync(t => t.IdTable == shared.IdTable && t.IdStatus == active.IdStatus),
            "a table still held by another Booking is not released");

        var cash = await Race(() => Settle(competingCash, cashOrder),
            () => PostAsync(colleague, otherCsrf, "SettleOrder", competingCash.IdBooking, cashOrder.IdOrder));
        Require(cash.All(x => x == (HttpStatusCode.OK, true)) &&
            await db.tblPointHistory.CountAsync(h => h.ReferenceId == cashOrder.IdOrder && h.ChangeType == "Earn") == 1 &&
            await db.tblBooking.AnyAsync(x => x.IdBooking == competingCash.IdBooking && x.IdStatus == 2),
            "concurrent cash requests record one settlement without finishing");
        var close = await Race(() => Finish(competingFinish),
            () => PostAsync(colleague, otherCsrf, "FinishBooking", competingFinish.IdBooking));
        Require(close.Count(x => x == (HttpStatusCode.OK, true)) == 1 &&
            close.Count(x => x == (HttpStatusCode.Conflict, false)) == 1, "concurrent Finish has one transition");
        var mixed = await Race(() => Settle(cashFinish, cashFinishOrder),
            () => PostAsync(colleague, otherCsrf, "FinishBooking", cashFinish.IdBooking));
        Require(mixed[0] == (HttpStatusCode.OK, true) &&
            (mixed[1] == (HttpStatusCode.OK, true) || mixed[1] == (HttpStatusCode.Conflict, false)) &&
            await db.tblOrder.AnyAsync(o => o.IdOrder == cashFinishOrder.IdOrder && o.PaymentTime != null) &&
            await db.tblBooking.AnyAsync(x => x.IdBooking == cashFinish.IdBooking &&
                x.IdStatus == (mixed[1].Success ? 4 : 2)), "concurrent cash and Finish respect paid evidence");

        var callback = Fixture.Callback();
        callback.OrderId = momo.MomoOrderId; callback.RequestId = momo.RequestId; callback.OrderInfo = momo.OrderInfo;
        callback.TransId = 8700000000L + momo.Id; callback.Signature = Fixture.Sign(callback);
        var ipn = await Race(async () =>
        {
            using var response = await guest.PostAsJsonAsync("/Cart/MomoNotify", callback);
            return (Status: response.StatusCode, Success: response.StatusCode == HttpStatusCode.NoContent);
        }, () => Finish(momoFinish));
        Require(ipn[0] == (HttpStatusCode.NoContent, true) &&
            (ipn[1] == (HttpStatusCode.OK, true) || ipn[1] == (HttpStatusCode.Conflict, false)) &&
            await db.tblMomoPayment.AnyAsync(p => p.Id == momo.Id && p.TransId == callback.TransId && p.State == MomoPaymentState.Succeeded) &&
            await db.tblBooking.AnyAsync(x => x.IdBooking == momoFinish.IdBooking &&
                x.IdStatus == (ipn[1].Success ? 4 : 2)), "IPN and concurrent Finish preserve receipt-first settlement");
        if (!ipn[1].Success)
            Require(await Finish(momoFinish) == (HttpStatusCode.OK, true), "Finish succeeds after verified MoMo settlement");
    }

    private static async Task<T[]> Race<T>(Func<Task<T>> first, Func<Task<T>> second)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<T> Run(Func<Task<T>> work) { await start.Task; return await work(); }
        var a = Run(first); var b = Run(second);
        start.SetResult();
        return await Task.WhenAll(a, b);
    }

    private static HttpClient Client(string url) => new(new HttpClientHandler
    { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = new Uri(url) };

    private static async Task<string> SignInAsync(HttpClient client, int id)
    {
        using var login = await client.GetAsync("/__checks/login/" + id);
        var html = await client.GetStringAsync("/Admin/Menu");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return token.Length > 0 ? WebUtility.HtmlDecode(token) : throw new Exception("Missing antiforgery token");
    }

    private static async Task<(HttpStatusCode Status, bool Success)> PostAsync(
        HttpClient client, string csrf, string action, int bookingId, int? orderId = null)
    {
        var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = csrf,
            ["BookingId"] = bookingId.ToString(CultureInfo.InvariantCulture), ["AmountGiven"] = "100000",
            ["PaymentMethod"] = "Ti\u1ec1n m\u1eb7t" };
        if (orderId.HasValue) fields["OrderId"] = orderId.Value.ToString(CultureInfo.InvariantCulture);
        using var form = new FormUrlEncodedContent(fields);
        using var response = await client.PostAsync("/Admin/Bookings/" + action, form);
        if (!response.IsSuccessStatusCode) return (response.StatusCode, false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, json.RootElement.GetProperty("success").GetBoolean());
    }

    private static async Task<string> Rows<T>(KDContext db, System.Linq.Expressions.Expression<Func<T, bool>>? filter = null)
        where T : class
    {
        var query = db.Set<T>().AsNoTracking();
        var rows = await (filter == null ? query : query.Where(filter)).ToListAsync();
        return JsonSerializer.Serialize(rows.Select(row => JsonSerializer.Serialize(db.Entry(row).Properties
            .OrderBy(property => property.Metadata.Name).ToDictionary(property => property.Metadata.Name, property => property.CurrentValue)))
            .OrderBy(row => row));
    }

    private static void Require(bool ok, string name)
    {
        if (!ok) throw new Exception("PHASE 2 FAIL: " + name);
        Console.WriteLine("PHASE 2 PASS: " + name);
    }
}
