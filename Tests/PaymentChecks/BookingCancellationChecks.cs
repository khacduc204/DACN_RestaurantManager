using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Migrations;
using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

internal static class BookingCancellationChecks
{
    public static void CheckMigration()
    {
        using var db = new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer().Options);
        var migration = new AddBookingCancellation();
        Require(!db.Database.HasPendingModelChanges(), "SQL Server model and snapshot agree");
        Require(migration.UpOperations.Count == 2 &&
            migration.UpOperations.OfType<CreateTableOperation>().Single().Name == "BookingCancellation" &&
            migration.UpOperations.OfType<CreateIndexOperation>().Single().Table == "BookingCancellation" &&
            migration.DownOperations.Single() is DropTableOperation { Name: "BookingCancellation" },
            "migration only adds the audit table and its index");
        var sql = db.GetService<IMigrator>().GenerateScript("20261117113258_AddOrderOriginalPriceSnapshot",
            "20261119220000_AddBookingCancellation");
        Require(sql.Contains("CREATE TABLE [BookingCancellation]", StringComparison.Ordinal) &&
            sql.Contains("REFERENCES [tblBooking] ([IdBooking])", StringComparison.Ordinal) &&
            sql.Contains("REFERENCES [tblUser] ([IdUser])", StringComparison.Ordinal) &&
            db.Database.GetDbConnection().State == System.Data.ConnectionState.Closed,
            "SQL Server migration script generated without a connection");
    }

    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        CheckMigration();
        var db = fixture.Db;
        db.ChangeTracker.Clear();
        var otherBranch = new tblBranch { BranchName = "Cancel fixture other", IsActive = true };
        db.Add(otherBranch);
        await db.SaveChangesAsync();
        var area = new tblArea { IdBranch = 1, isActive = true };
        var otherArea = new tblArea { IdBranch = otherBranch.IdBranch, isActive = true };
        var reserved = await db.tblTable_status.SingleAsync(s => s.StatusName == "\u0111\u00e3 \u0111\u1eb7t");
        var available = await db.tblTable_status.SingleAsync(s => s.StatusName == "B\u00e0n tr\u1ed1ng");
        var date = DateTime.Today.AddDays(86);
        tblBooking Booking(int status = 1, int branch = 1) => new()
        {
            IdBranch = branch, IdStatus = status, isActive = status is 1 or 2, BookingDate = date,
            Table = new tblTable { Area = branch == 1 ? area : otherArea, isActive = true, Status = reserved }
        };
        tblOrder Order(tblBooking booking, bool paid = false)
        {
            var order = new tblOrder { Booking = booking, OrderDate = date, TotalAmount = 0,
                OriginalAmount = 0, PaymentTime = paid ? date : null };
            db.Add(order);
            return order;
        }
        void Receipt(tblOrder order, MomoPaymentState state)
        {
            var key = Guid.NewGuid().ToString("N");
            db.Add(new tblMomoPayment { Order = order, MomoOrderId = key, RequestId = key,
                PartnerCode = "test-cancel", State = state, Amount = 1000 });
        }

        var empty = Booking();
        var draft = Booking(); Order(draft);
        var paid = Booking(); Order(paid, paid: true);
        var received = Booking(); Receipt(Order(received), MomoPaymentState.PaymentReceived);
        var review = Booking(); Receipt(Order(review), MomoPaymentState.NeedsReview);
        var pending = Booking(); Receipt(Order(pending), MomoPaymentState.Pending);
        var unknown = Booking(); Receipt(Order(unknown), (MomoPaymentState)99);
        var multi = Booking(); Receipt(Order(multi), MomoPaymentState.Failed); Receipt(Order(multi), MomoPaymentState.NeedsReview);
        var serving = Booking(2);
        var finished = Booking(4);
        var cancelled = Booking(3);
        var forbidden = Booking(branch: otherBranch.IdBranch);
        var prepaid = Booking(); prepaid.PrePayment = 1000;
        var race = Booking();
        db.AddRange(empty, serving, finished, cancelled, forbidden, prepaid, race);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using var first = await LoginAsync(url, 3);
        using var second = await LoginAsync(url, 93);
        var firstToken = await TokenAsync(first);
        var secondToken = await TokenAsync(second);
        async Task<string> Financial() => string.Join("|", await Rows<tblOrder>(db), await Rows<tblOrder_detail>(db),
            await Rows<tblMomoPayment>(db), await Rows<tblOrder_cancelled>(db), await Rows<tblPointHistory>(db),
            await Rows<tblMembershipCard>(db));
        async Task<string> Snapshot() => string.Join("|", await Financial(), await Rows<tblBooking>(db),
            await Rows<tblTable>(db), await Rows<BookingCancellation>(db));

        async Task Denied(tblBooking booking, string name, HttpStatusCode status = HttpStatusCode.Conflict,
            string? messagePart = null, int? postedStatus = null)
        {
            var before = await Snapshot();
            var result = await CancelAsync(first, firstToken, booking, postedStatus);
            Require(result.Status == status && !result.Success && before == await Snapshot() &&
                (messagePart == null || result.Message.Contains(messagePart, StringComparison.OrdinalIgnoreCase)), name);
        }

        await Denied(draft, "empty Draft requires separate Void", messagePart: "Void");
        await Denied(paid, "Paid requires reconciliation without Order audit");
        await Denied(received, "PaymentReceived blocks cancellation");
        await Denied(review, "NeedsReview blocks cancellation");
        await Denied(pending, "Pending blocks cancellation");
        await Denied(unknown, "unknown payment state blocks cancellation");
        await Denied(multi, "second of multiple Orders blocks cancellation", messagePart: "giao d\u1ecbch");
        await Denied(serving, "Serving is denied without releasing the table", messagePart: "k\u1ebft th\u00fac");
        await Denied(finished, "Finished is denied");
        await Denied(cancelled, "already Cancelled is denied");
        await Denied(forbidden, "wrong branch is denied", HttpStatusCode.Forbidden);
        await Denied(prepaid, "prepayment requires reconciliation");
        await Denied(empty, "caller cannot specify another status", HttpStatusCode.BadRequest, postedStatus: 4);

        var beforeSuccess = await Financial();
        var success = await CancelAsync(first, firstToken, empty);
        Require(success is { Status: HttpStatusCode.OK, Success: true } && beforeSuccess == await Financial() &&
            await db.tblBooking.AnyAsync(b => b.IdBooking == empty.IdBooking && !b.isActive && b.IdStatus == 3) &&
            await db.tblTables.AnyAsync(t => t.IdTable == empty.IdTable && t.IdStatus == available.IdStatus) &&
            await db.BookingCancellations.AnyAsync(c => c.BookingId == empty.IdBooking && c.CancelledByUserId == 3 &&
                c.CancelledAtUtc != default && c.Reason == "cancel-fixture-reason"),
            "Reserved without Orders commits Booking audit and releases its table; Order/payment history stays intact");
        var details = await first.GetStringAsync("/Admin/Bookings/Details/" + empty.IdBooking);
        var history = await first.GetStringAsync("/Admin/Bookings/History?date=" + date.ToString("yyyy-MM-dd"));
        Require(details.Contains("cancel-fixture-reason") && history.Contains("cancel-fixture-reason"),
            "Details and History render Booking-targeted audit");
        await Denied(empty, "repeat request cannot add a second audit entry");

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<(HttpStatusCode Status, bool Success, string Message)> Compete(HttpClient client, string token)
        {
            await start.Task;
            return await CancelAsync(client, token, race);
        }
        var a = Compete(first, firstToken);
        var b = Compete(second, secondToken);
        start.SetResult();
        var results = await Task.WhenAll(a, b);
        Require(results.Count(r => r is { Status: HttpStatusCode.OK, Success: true }) == 1 &&
            results.Count(r => r is { Status: HttpStatusCode.Conflict, Success: false }) == 1 &&
            beforeSuccess == await Financial() &&
            await db.BookingCancellations.CountAsync(c => c.BookingId == race.IdBooking) == 1 &&
            await db.tblBooking.AnyAsync(x => x.IdBooking == race.IdBooking && x.IdStatus == 3 && !x.isActive) &&
            await db.tblTables.AnyAsync(t => t.IdTable == race.IdTable && t.IdStatus == available.IdStatus),
            "two employees concurrently cancelling commit one transition and one Booking audit");
    }

    private static async Task<string> Rows<T>(KDContext db) where T : class => JsonSerializer.Serialize(
        (await db.Set<T>().AsNoTracking().ToListAsync()).Select(row => JsonSerializer.Serialize(db.Entry(row).Properties
            .OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue))).OrderBy(s => s));

    internal static async Task<HttpClient> LoginAsync(string url, int userId)
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false })
            { BaseAddress = new Uri(url) };
        using var response = await client.GetAsync("/__checks/login/" + userId);
        return client;
    }

    internal static async Task<string> TokenAsync(HttpClient client)
    {
        var html = await client.GetStringAsync("/Admin/Menu");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return token.Length > 0 ? WebUtility.HtmlDecode(token) : throw new Exception("Missing antiforgery token.");
    }

    private static async Task<(HttpStatusCode Status, bool Success, string Message)> CancelAsync(
        HttpClient client, string token, tblBooking booking, int? postedStatus = null)
    {
        var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token,
            ["BookingId"] = booking.IdBooking.ToString(), ["Reason"] = "cancel-fixture-reason" };
        if (postedStatus.HasValue) fields["StatusId"] = postedStatus.Value.ToString();
        using var form = new FormUrlEncodedContent(fields);
        using var response = await client.PostAsync("/Admin/Bookings/Cancel", form);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var body = json.RootElement;
        return (response.StatusCode, body.GetProperty("success").GetBoolean(),
            body.TryGetProperty("message", out var message) ? message.GetString() ?? "" : "");
    }

    private static void Require(bool ok, string name)
    {
        if (!ok) throw new Exception("CANCEL FAIL: " + name);
        Console.WriteLine("CANCEL PASS: " + name);
    }
}
