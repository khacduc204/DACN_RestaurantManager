using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal static class AdditionalOrderChecks
{
    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        using (var model = new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer().Options))
        {
            var sql = model.GetService<IMigrator>().GenerateScript("20261119230000_AddBookingServiceFinish",
                "20261120090000_AddBookingServiceStart");
            Check(!model.Database.HasPendingModelChanges() && sql.Contains("[ServiceStartedAtUtc] datetime2 NULL") &&
                model.Database.GetDbConnection().State == System.Data.ConnectionState.Closed,
                "clock migration matches SQL Server model without connecting");
        }
        var db = fixture.Db;
        db.ChangeTracker.Clear();
        var active = await db.tblTable_status.SingleAsync(s => s.StatusName == "\u0110ang ph\u1ee5c v\u1ee5");
        var otherBranch = new tblBranch { BranchName = "Additional order other", IsActive = true };
        var area = new tblArea { IdBranch = 1, isActive = true };
        var foreignArea = new tblArea { Branch = otherBranch, isActive = true };
        tblMenuItem Item(string title, int price, int discount) => new()
        {
            IdCategory = 1, Title = title, IsActive = true, Price = price, PriceSale = discount,
            CreatedDate = DateTime.UtcNow, ModifiedDate = DateTime.UtcNow
        };
        var regular = Item("Additional regular", 125000, 0);
        var sale = Item("Additional sale", 160000, 130000);
        var fail = Item("Additional failure", 130000, 0);
        db.AddRange(area, foreignArea, regular, sale, fail);
        await db.SaveChangesAsync();
        var start = DateTime.UtcNow.AddHours(-1);
        tblBooking Booking(int status = 2, bool foreign = false)
        {
            var entity = new tblBooking { IdBranch = foreign ? otherBranch.IdBranch : 1, IdCustomer = 1,
                IdStatus = status, isActive = status is 1 or 2, BookingDate = DateTime.Today.AddDays(6),
                ServiceStartedAtUtc = status == 2 ? start : null,
                Table = new tblTable { Area = foreign ? foreignArea : area, Status = active, isActive = true } };
            db.Add(entity);
            return entity;
        }
        tblOrder Existing(tblBooking booking, bool paid = true)
        {
            var entity = new tblOrder { Booking = booking, IdCustomer = 1, OrderDate = DateTime.Today, TimeIn = start,
                TotalAmount = 125000, OriginalAmount = 125000, PaymentTime = paid ? start.AddMinutes(5) : null,
                TotalCost = paid ? 125000 : null, PaymentMethod = paid ? "Ti\u1ec1n m\u1eb7t" : null };
            db.Add(new tblOrder_detail { Order = entity, MenuItem = regular, Quantity = 1, PriceSale = 125000,
                OriginalPrice = 125000, Amount = 125000 });
            return entity;
        }
        var serving = Booking(); var paid = Existing(serving);
        var reserved = Booking(1); var finished = Booking(4); var cancelled = Booking(3);
        var foreign = Booking(foreign: true);
        var unknown = Booking(); Existing(unknown).OriginalAmount = null;
        var open = Booking(); Existing(open, false);
        var received = Booking(); var review = Booking();
        foreach (var (booking, state) in new[] { (received, MomoPaymentState.PaymentReceived), (review, MomoPaymentState.NeedsReview) })
        {
            var key = Guid.NewGuid().ToString("N");
            db.Add(new tblMomoPayment { Order = Existing(booking, false), PartnerCode = "test", MomoOrderId = key,
                RequestId = key, State = state, Amount = 125000, OrderTotal = 125000 });
        }
        var race = Booking(); Existing(race);
        var raceFinish = Booking(); Existing(raceFinish);
        var raceCash = Booking(); var cashTarget = Existing(raceCash, false);
        var rollback = Booking(); Existing(rollback);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using var admin = Client(url);
        using var colleague = Client(url);
        var token = await Login(admin, 3);
        var token2 = await Login(colleague, 93);
        Task<(HttpStatusCode Status, int? OrderId)> Add(tblBooking booking, tblMenuItem? item = null, int quantity = 1) =>
            Post(admin, token, "/Admin/Bookings/CreateAdditionalOrder", booking.IdBooking,
                itemId: (item ?? regular).IdMenuItem, quantity: quantity);
        async Task<string> Snapshot() => string.Join("|", await Rows<tblBooking>(db), await Rows<tblOrder>(db),
            await Rows<tblOrder_detail>(db), await Rows<tblTable>(db), await Rows<tblMomoPayment>(db),
            await Rows<tblPointHistory>(db), await Rows<tblMembershipCard>(db));
        async Task Denied(tblBooking booking, string name, HttpStatusCode status = HttpStatusCode.Conflict,
            tblMenuItem? item = null, int quantity = 1)
        {
            var before = await Snapshot();
            Check((await Add(booking, item, quantity)).Status == status && before == await Snapshot(), name);
        }

        await Denied(reserved, "Reserved rejects an additional Order");
        await Denied(finished, "Finished rejects an additional Order");
        await Denied(cancelled, "Cancelled rejects an additional Order");
        await Denied(foreign, "cross-branch employee denied", HttpStatusCode.Forbidden);
        await Denied(unknown, "unverified legacy financial evidence denied");
        await Denied(open, "existing Open denies creation");
        await Denied(received, "PaymentReceived denies creation");
        await Denied(review, "NeedsReview denies creation");
        await Denied(serving, "overflow does not create partial rows", HttpStatusCode.BadRequest, regular, int.MaxValue);

        var original = await OrderRow(db, paid.IdOrder);
        var clockBefore = await Rows<tblBooking>(db);
        var create = await Add(serving, regular, 2);
        Check(create is { Status: HttpStatusCode.OK, OrderId: not null }, "Serving with verified Paid Order opens a new Order");
        var orderId = create.OrderId!.Value;
        var created = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == orderId);
        var detail = await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.IdOrder == orderId);
        Check(created.IdBooking == serving.IdBooking && created.TimeIn == null && created.TimeOut == null &&
            created.PaymentTime == null && created.PointsEarned == 0 &&
            created.TotalAmount == 250000 && detail.PriceSale == 125000 && detail.OriginalPrice == 125000 &&
            clockBefore == await Rows<tblBooking>(db) && original == await OrderRow(db, paid.IdOrder),
            "new Order preserves Booking clock and Paid history, PriceSale=0 uses Price");
        var html = await admin.GetStringAsync($"/Admin/Bookings/CurrentOrder?bookingId={serving.IdBooking}&orderId={orderId}");
        Check(html.Contains("data-service-state=\"serving\"") && !html.Contains("id=\"checkInForm\"") &&
            !html.Contains("data-item-edit-state=\"locked\""), "explicit new Order is reachable and editable without a new clock");
        var edit = await Post(admin, token, "/Admin/Bookings/AddMenuItem", serving.IdBooking, orderId, sale.IdMenuItem);
        Check(edit.Status == HttpStatusCode.OK &&
            await db.tblOrder_detail.AnyAsync(d => d.IdOrder == orderId && d.IdMenuItem == sale.IdMenuItem && d.PriceSale == 130000),
            "explicit edit of the sole Open Order preserves the discounted snapshot");
        await Denied(serving, "the new Open Order prevents another creation");
        var beforeFinish = await Snapshot();
        Check((await Post(admin, token, "/Admin/Bookings/FinishBooking", serving.IdBooking)).Status == HttpStatusCode.Conflict &&
            beforeFinish == await Snapshot(), "Finish refuses the unhandled additional Order");
        Check((await Post(admin, token, "/Admin/Bookings/SettleOrder", serving.IdBooking, orderId)).Status == HttpStatusCode.OK,
            "additional Order settles");
        var afterCash = await Snapshot();
        Check((await Post(admin, token, "/Admin/Bookings/SettleOrder", serving.IdBooking, orderId)).Status == HttpStatusCode.OK &&
            afterCash == await Snapshot() && original == await OrderRow(db, paid.IdOrder) &&
            await db.tblPointHistory.CountAsync(h => h.ReferenceId == orderId && h.ChangeType == "Earn") == 1,
            "additional settlement is idempotent and leaves the old Order intact");
        Check((await Post(admin, token, "/Admin/Bookings/FinishBooking", serving.IdBooking)).Status == HttpStatusCode.OK,
            "Finish succeeds after both Orders are handled");

        var concurrent = await Race(() => Add(race, sale), () => Post(colleague, token2,
            "/Admin/Bookings/CreateAdditionalOrder", race.IdBooking, itemId: sale.IdMenuItem));
        Check(concurrent.Count(x => x.Status == HttpStatusCode.OK) == 1 && concurrent.Count(x => x.Status == HttpStatusCode.Conflict) == 1 &&
            await db.tblOrder.CountAsync(o => o.IdBooking == race.IdBooking && o.PaymentTime == null) == 1,
            "two employees produce at most one Open Order");
        var withFinish = await Race(() => Add(raceFinish), () => Post(colleague, token2, "/Admin/Bookings/FinishBooking", raceFinish.IdBooking));
        Check(withFinish.Count(x => x.Status == HttpStatusCode.OK) == 1 && withFinish.Count(x => x.Status == HttpStatusCode.Conflict) == 1 &&
            await db.tblBooking.AnyAsync(b => b.IdBooking == raceFinish.IdBooking && b.IdStatus == (withFinish[0].Status == HttpStatusCode.OK ? 2 : 4)) &&
            await db.tblOrder.CountAsync(o => o.IdBooking == raceFinish.IdBooking && o.PaymentTime == null)
                == (withFinish[0].Status == HttpStatusCode.OK ? 1 : 0), "Create/Finish serialize without creating after finish");
        var withCash = await Race(() => Add(raceCash), () => Post(colleague, token2, "/Admin/Bookings/SettleOrder",
            raceCash.IdBooking, cashTarget.IdOrder));
        Check(withCash[1].Status == HttpStatusCode.OK &&
            await db.tblOrder.CountAsync(o => o.IdBooking == raceCash.IdBooking && o.PaymentTime == null)
                == (withCash[0].Status == HttpStatusCode.OK ? 1 : 0), "Create/Settle serialize without two Open Orders");

        // Only this in-memory database uses a faulting trigger.
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER additional_fixture_failure BEFORE INSERT ON tblOrder_detail BEGIN SELECT RAISE(ABORT, 'fixture failure'); END");
        try { await Denied(rollback, "failure writing first detail rolls back the new header", HttpStatusCode.ServiceUnavailable, fail); }
        finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER additional_fixture_failure"); }
        var walkIn = await Post(admin, token, "/Admin/Book/CreateWalkIn", 0);
        Check(walkIn.Status == HttpStatusCode.OK &&
            await db.tblBooking.AnyAsync(b => b.Note == "WalkIn Phase3 fixture" && b.IdStatus == 2 &&
                b.ServiceStartedAtUtc != null && b.tblOrder.Count == 1), "WalkIn creates Booking clock and one first Order");
    }

    private static async Task<string> OrderRow(KDContext db, int id) =>
        JsonSerializer.Serialize((await db.tblOrder.AsNoTracking().Where(o => o.IdOrder == id).ToListAsync()).Select(o =>
            db.Entry(o).Properties.ToDictionary(property => property.Metadata.Name, property => property.CurrentValue)));

    private static async Task<string> Rows<T>(KDContext db) where T : class => JsonSerializer.Serialize(
        (await db.Set<T>().AsNoTracking().ToListAsync()).Select(e => JsonSerializer.Serialize(db.Entry(e).Properties
            .OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue))).OrderBy(s => s));

    private static async Task<T[]> Race<T>(Func<Task<T>> a, Func<Task<T>> b)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<T> Execute(Func<Task<T>> action) { await gate.Task; return await action(); }
        var one = Execute(a); var two = Execute(b);
        gate.SetResult();
        return await Task.WhenAll(one, two);
    }

    private static HttpClient Client(string url) => new(new HttpClientHandler
    { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = new Uri(url) };

    private static async Task<string> Login(HttpClient client, int userId)
    {
        using var login = await client.GetAsync("/__checks/login/" + userId);
        var html = await client.GetStringAsync("/Admin/Menu");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return token.Length > 0 ? WebUtility.HtmlDecode(token) : throw new Exception("Missing token");
    }

    private static async Task<(HttpStatusCode Status, int? OrderId)> Post(HttpClient client, string token, string route,
        int bookingId, int? orderId = null, int? itemId = null, int quantity = 1)
    {
        var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["BookingId"] = bookingId.ToString(),
            ["AmountGiven"] = "1500000", ["PaymentMethod"] = "Ti\u1ec1n m\u1eb7t", ["Quantity"] = quantity.ToString(),
            ["BranchId"] = "1", ["Guests"] = "2", ["Note"] = "WalkIn Phase3 fixture" };
        if (orderId.HasValue) fields["OrderId"] = orderId.ToString()!;
        if (itemId.HasValue) fields["MenuItemId"] = itemId.ToString()!;
        using var form = new FormUrlEncodedContent(fields);
        using var response = await client.PostAsync(route, form);
        if (!response.IsSuccessStatusCode) return (response.StatusCode, null);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var ok = json.RootElement.GetProperty("success").GetBoolean();
        return (ok ? response.StatusCode : HttpStatusCode.BadRequest,
            json.RootElement.TryGetProperty("orderId", out var value) ? value.GetInt32() : null);
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception("PHASE 3 FAIL: " + description);
        Console.WriteLine("PHASE 3 PASS: " + description);
    }
}
