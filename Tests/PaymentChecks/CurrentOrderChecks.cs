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

internal static class CurrentOrderChecks
{
    private static bool Success(JsonResult result) => JsonSerializer.SerializeToElement(result.Value).GetProperty("success").GetBoolean();
    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception($"CurrentOrder check failed: {name}");
        Console.WriteLine($"CURRENT ORDER PASS: {name}");
    }

    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        var db = fixture.Db;
        db.ChangeTracker.Clear();
        db.tblRolePermission.Add(new tblRolePermission { IdRole = 2, PermissionKey = PermissionKeys.BookingManagement, IsAllowed = true });
        var idle = new tblTable_status { StatusName = "Bàn trống", isActive = true };
        var serving = new tblTable_status { StatusName = "Đang phục vụ", isActive = true };
        var table = new tblTable { TableName = "Check-in test", isActive = true, Status = idle,
            Area = new tblArea { IdBranch = 1, isActive = true } };
        db.AddRange(serving, table); await db.SaveChangesAsync();
        async Task<tblBooking> Booking(int status = 1, bool active = true, bool assigned = true)
        {
            var booking = new tblBooking { IdBranch = 1, IdCustomer = 1, IdStatus = status, isActive = active,
                IdTable = assigned ? table.IdTable : null, BookingDate = DateTime.Today };
            db.Add(booking); await db.SaveChangesAsync(); return booking;
        }
        var pending = await Booking();
        var missingTime = await Booking();
        var prepaidAt = new DateTime(2026, 1, 2, 3, 4, 5);
        db.Add(new tblOrder { IdBooking = missingTime.IdBooking, IdCustomer = 1, OrderDate = DateTime.Today,
            PaymentTime = prepaidAt, PaymentMethod = "Ví MoMo", PointsEarned = 10 });
        var cancelled = await Booking(3); var completed = await Booking(4); var inactive = await Booking(active: false);
        var noTable = await Booking(assigned: false);
        var timedOut = await Booking();
        db.Add(new tblOrder { IdBooking = timedOut.IdBooking, IdCustomer = 1, OrderDate = DateTime.Today, TimeOut = DateTime.Today });
        await db.SaveChangesAsync();

        HttpClient Client() => new(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false })
        { BaseAddress = new Uri(url) };
        using var admin = Client(); using var customer = Client(); using var anonymous = Client();
        await admin.GetAsync("/__checks/login/3"); await customer.GetAsync("/__checks/login/1");
        string Path(int id) => $"/Admin/Bookings/CurrentOrder?bookingId={id}";
        async Task<string> Html(int id)
        {
            using var response = await admin.GetAsync(Path(id));
            if (response.StatusCode != HttpStatusCode.OK) throw new Exception($"GET CurrentOrder failed: {response.StatusCode}");
            return await response.Content.ReadAsStringAsync();
        }
        string Token(string html)
        {
            var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
            if (!match.Success) throw new Exception("Missing antiforgery token.");
            return WebUtility.HtmlDecode(match.Groups[1].Value);
        }
        async Task<object[]> Rows<T>() where T : class => (await db.Set<T>().AsNoTracking().ToListAsync())
            .Select(e => (object)db.Entry(e).Properties.OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue)).ToArray();
        async Task<string> Snapshot() => JsonSerializer.Serialize(new {
            Bookings = await Rows<tblBooking>(), Orders = await Rows<tblOrder>(), Details = await Rows<tblOrder_detail>(),
            Tables = await Rows<tblTable>(), Cards = await Rows<tblMembershipCard>(), Points = await Rows<tblPointHistory>(), Payments = await Rows<tblMomoPayment>() });
        async Task<bool> CheckIn(HttpClient client, int id, string token)
        {
            using var response = await client.PostAsync("/Admin/Bookings/CheckIn", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["bookingId"] = id.ToString(), ["__RequestVerificationToken"] = token }));
            if (response.StatusCode != HttpStatusCode.OK) throw new Exception($"CheckIn POST failed: {response.StatusCode}");
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.GetProperty("success").GetBoolean();
        }
        var before = await Snapshot();
        var html = await Html(pending.IdBooking);
        Assert(html.Contains("id=\"checkInForm\"") && html.Contains("data-service-state=\"pending\""), "pending GET renders explicit POST check-in form");
        foreach (var booking in new[] { pending, missingTime, cancelled, completed, inactive, timedOut })
        {
            var page = await Html(booking.IdBooking); await Html(booking.IdBooking);
            if (booking.IdStatus is 3 or 4 || !booking.isActive || booking == timedOut)
                Assert(page.Contains("data-service-state=\"closed\"") && !page.Contains("id=\"checkInForm\"") &&
                    Regex.IsMatch(page, "<fieldset[^>]*\\sdisabled"), "closed GET has no check-in form and disables edit controls");
        }
        Assert(before == await Snapshot(), "repeated GET on missing/existing/missing-TimeIn/closed orders changes no business rows");
        Assert((await admin.GetAsync($"/Admin/Bookings/CheckIn?bookingId={pending.IdBooking}")).StatusCode == HttpStatusCode.MethodNotAllowed,
            "CheckIn rejects GET");
        using (var invalid = await admin.PostAsync("/Admin/Bookings/CheckIn", new FormUrlEncodedContent(new Dictionary<string, string> { ["bookingId"] = pending.IdBooking.ToString() })))
            Assert(invalid.StatusCode == HttpStatusCode.BadRequest, "CheckIn rejects missing antiforgery token");
        using (var invalid = await admin.PostAsync("/Admin/Bookings/CheckIn", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["bookingId"] = pending.IdBooking.ToString(), ["__RequestVerificationToken"] = "invalid" })))
            Assert(invalid.StatusCode == HttpStatusCode.BadRequest, "CheckIn rejects invalid antiforgery token");
        Assert((await anonymous.GetAsync(Path(pending.IdBooking))).StatusCode == HttpStatusCode.Redirect &&
            (await customer.GetAsync(Path(pending.IdBooking))).StatusCode == HttpStatusCode.Redirect, "anonymous and Customer cannot open admin CurrentOrder");
        foreach (var client in new[] { anonymous, customer })
        {
            using var denied = await client.PostAsync("/Admin/Bookings/CheckIn", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["bookingId"] = pending.IdBooking.ToString() }));
            Assert(denied.StatusCode == HttpStatusCode.Redirect, "anonymous and Customer cannot POST CheckIn");
        }
        var token = Token(html);
        foreach (var booking in new[] { cancelled, completed, inactive, noTable, timedOut })
            Assert(!await CheckIn(admin, booking.IdBooking, token), "POST rejects cancelled/completed/inactive/unassigned/timed-out booking");
        Assert(!await CheckIn(admin, int.MaxValue, token), "POST rejects nonexistent booking");
        Assert(before == await Snapshot(), "invalid methods/tokens and invalid business states change no business rows");
        var permission = await db.tblRolePermission.SingleAsync(p => p.IdRole == 2 && p.PermissionKey == PermissionKeys.BookingManagement);
        permission.IsAllowed = false; await db.SaveChangesAsync();
        using (var denied = await admin.PostAsync("/Admin/Bookings/CheckIn", new FormUrlEncodedContent(new Dictionary<string, string>
        { ["bookingId"] = pending.IdBooking.ToString(), ["__RequestVerificationToken"] = token })))
            Assert(denied.StatusCode == HttpStatusCode.Redirect, "admin with denied permission cannot CheckIn");
        permission.IsAllowed = true; await db.SaveChangesAsync();
        Assert(await CheckIn(admin, pending.IdBooking, token), "valid POST creates missing order and checks in");
        db.ChangeTracker.Clear();
        var order = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdBooking == pending.IdBooking);
        Assert(order.TimeIn.HasValue && order.IdTable == table.IdTable &&
            (await db.tblBooking.AsNoTracking().SingleAsync(b => b.IdBooking == pending.IdBooking)).IdStatus == 2 &&
            (await db.tblTables.AsNoTracking().SingleAsync(t => t.IdTable == table.IdTable)).IdStatus == serving.IdStatus, "POST sets order TimeIn and serving table/booking states");
        before = await Snapshot();
        Assert(await CheckIn(admin, pending.IdBooking, token), "repeated POST succeeds for already checked-in order");
        Assert(before == await Snapshot(), "repeated POST preserves TimeIn and creates no duplicate");
        var servingHtml = await Html(pending.IdBooking);
        Assert(servingHtml.Contains("data-service-state=\"serving\"") && !servingHtml.Contains("id=\"checkInForm\""), "GET after check-in shows serving state");
        Assert(before == await Snapshot(), "GET after POST still writes nothing");
        Assert(await CheckIn(admin, missingTime.IdBooking, token), "POST fills missing TimeIn on an existing order");
        Assert(await db.tblOrder.CountAsync(o => o.IdBooking == missingTime.IdBooking) == 1, "existing order is reused");
        var prepaid = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdBooking == missingTime.IdBooking);
        Assert(!prepaid.TimeIn.HasValue && prepaid.PaymentTime == prepaidAt && prepaid.PaymentMethod == "Ví MoMo" &&
            prepaid.PointsEarned == 10 && await db.tblBooking.AnyAsync(b => b.IdBooking == missingTime.IdBooking && b.ServiceStartedAtUtc != null),
            "CheckIn permits prepaid service and preserves payment timestamp/method/points");
        Console.WriteLine("Completed CurrentOrder/CheckIn HTTP checks against isolated SQLite.");
    }

    public static async Task RunSqlAsync(DbContextOptions<KDContext> options)
    {
        await using var db = new KDContext(options);
        var waitingStatus = new tblBooking_status();
        db.Add(waitingStatus); await db.SaveChangesAsync();
        var servingStatus = new tblBooking_status();
        db.Add(servingStatus); await db.SaveChangesAsync();
        if (waitingStatus.IdStatus != 1 || servingStatus.IdStatus != 2) throw new Exception("Unexpected IDs in fresh SQL test database.");
        var serving = new tblTable_status { StatusName = "Đang phục vụ", isActive = true };
        var table = new tblTable { TableName = "Concurrent check-in", isActive = true, Area = new tblArea { IdBranch = 1, isActive = true } };
        var booking = new tblBooking { IdBranch = 1, Table = table, IdStatus = 1, isActive = true, BookingDate = DateTime.Today };
        db.AddRange(serving, booking); await db.SaveChangesAsync();
        async Task<bool> Send()
        {
            await using var independent = new KDContext(options);
            var controller = new BookingsController(independent, NullLogger<BookingsController>.Instance, new NoNotifications(),
                new MomoSettlementService(independent, Fixture.Gateway(), new MembershipService(independent)))
            { ControllerContext = new ControllerContext { HttpContext = Fixture.CashierContext(1) }, Url = new TestUrlHelper() };
            return Success((JsonResult)await controller.CheckIn(booking.IdBooking));
        }
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 2).Select(_ => Task.Run(async () => { await gate.Task; return await Send(); })).ToArray();
        gate.SetResult();
        Assert((await Task.WhenAll(tasks)).All(x => x), "SQL concurrent CheckIn requests both succeed using independent contexts");
        var order = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdBooking == booking.IdBooking);
        Assert(order.TimeIn.HasValue, "SQL concurrency creates exactly one order with TimeIn");
        Assert(await Send(), "SQL repeated CheckIn succeeds");
        Assert((await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdBooking == booking.IdBooking)).TimeIn == order.TimeIn,
            "SQL replay preserves original TimeIn");
        Assert((await db.tblBooking.AsNoTracking().SingleAsync(b => b.IdBooking == booking.IdBooking)).IdStatus == 2 &&
            (await db.tblTables.AsNoTracking().SingleAsync(t => t.IdTable == table.IdTable)).IdStatus == serving.IdStatus,
            "SQL booking and table states commit with the order");
    }
}
