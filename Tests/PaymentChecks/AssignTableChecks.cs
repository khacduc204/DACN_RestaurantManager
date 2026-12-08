using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;

internal static class AssignTableChecks
{
    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        var db = fixture.Db;
        db.ChangeTracker.Clear();
        var otherBranch = new tblBranch { BranchName = "AssignTable other branch", IsActive = true };
        var localArea = new tblArea { AreaName = "AssignTable local", IdBranch = 1, isActive = true };
        var otherArea = new tblArea { AreaName = "AssignTable other", Branch = otherBranch, isActive = true };
        var reserved = new tblTable_status { StatusName = "\u0111\u00e3 \u0111\u1eb7t", isActive = true };
        var serving = await db.tblTable_status.SingleAsync(s => s.StatusName == "\u0110ang ph\u1ee5c v\u1ee5");
        db.AddRange(localArea, otherArea, reserved,
            new tblUser { IdUser = 93, IdRole = 2, UserName = "assign-table-second", Password = "test-only", IsActive = true });
        await db.SaveChangesAsync();

        tblTable Table(tblArea area, bool active = true) => new() { TableName = area.AreaName, Area = area, isActive = active };
        tblBooking Booking(int? branch, string slot, int status = 1, tblTable? table = null) => new()
        {
            IdBranch = branch, IdStatus = status, isActive = true, BookingDate = DateTime.Today.AddDays(80),
            TimeSlot = slot, Table = table
        };

        var local = Table(localArea);
        var foreign = Table(otherArea);
        var inactive = Table(localArea, false);
        var occupied = Table(localArea);
        var raceTable = Table(localArea);
        var movingFrom = Table(localArea);
        movingFrom.Status = serving;
        var movingTo = Table(localArea);
        var booking = Booking(1, "18:00");
        var noBranch = Booking(null, "18:00");
        var other = Booking(otherBranch.IdBranch, "18:00");
        var cancelled = Booking(1, "18:00", 3);
        var moving = Booking(1, "18:00", 2, movingFrom);
        var occupant = Booking(1, "17:00", 2, occupied);
        var sameSlot = Booking(1, "18:00");
        var first = Booking(1, "19:00");
        var second = Booking(1, "19:00");
        db.AddRange(local, foreign, inactive, occupied, raceTable, movingFrom, movingTo,
            booking, noBranch, other, cancelled, moving, occupant, sameSlot, first, second);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using var client = await LoginAsync(url, 3);
        using var competitor = await LoginAsync(url, 93);
        var token = await TokenAsync(client);
        var competitorToken = await TokenAsync(competitor);

        async Task<string> SnapshotAsync()
        {
            var bookings = await db.tblBooking.AsNoTracking().OrderBy(b => b.IdBooking)
                .Select(b => new { b.IdBooking, b.IdBranch, b.IdTable, b.IdStatus, b.isActive }).ToListAsync();
            var tables = await db.tblTables.AsNoTracking().OrderBy(t => t.IdTable)
                .Select(t => new { t.IdTable, t.IdStatus, t.IdArea, t.isActive }).ToListAsync();
            return JsonSerializer.Serialize(new { bookings, tables });
        }

        async Task DeniedAsync(tblBooking target, tblTable table, string name, HttpStatusCode status = HttpStatusCode.OK)
        {
            var before = await SnapshotAsync();
            var response = await AssignAsync(client, token, target, table);
            Assert(response == (status, false) && before == await SnapshotAsync(), name);
        }

        await DeniedAsync(booking, foreign, "cross-branch table rejected");
        await DeniedAsync(noBranch, local, "missing Booking branch requires reconciliation");
        await DeniedAsync(booking, inactive, "inactive table rejected");
        await DeniedAsync(booking, occupied, "serving Booking occupies table even in a different slot");
        await DeniedAsync(other, foreign, "role permission alone cannot authorize another branch", HttpStatusCode.Forbidden);
        await DeniedAsync(cancelled, local, "cancelled Booking rejected");

        Assert(await AssignAsync(client, token, booking, local) == (HttpStatusCode.OK, true) &&
            await db.tblBooking.AnyAsync(b => b.IdBooking == booking.IdBooking && b.IdBranch == 1 && b.IdTable == local.IdTable) &&
            await db.tblTables.AnyAsync(t => t.IdTable == local.IdTable && t.IdStatus == reserved.IdStatus),
            "same branch assigns table and preserves branch");
        Assert(await AssignAsync(client, token, moving, movingTo) == (HttpStatusCode.OK, true) &&
            await db.tblBooking.AnyAsync(b => b.IdBooking == moving.IdBooking && b.IdTable == movingTo.IdTable && b.IdStatus == 2) &&
            await db.tblTables.AnyAsync(t => t.IdTable == movingTo.IdTable && t.IdStatus == serving.IdStatus) &&
            !await db.tblTables.AnyAsync(t => t.IdTable == movingFrom.IdTable && t.IdStatus == serving.IdStatus),
            "serving transfer keeps destination serving and releases previous table");
        await DeniedAsync(sameSlot, local, "same-slot reservation rejected");

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<(HttpStatusCode, bool)> RaceAsync(HttpClient employee, string csrf, tblBooking target)
        {
            await start.Task;
            return await AssignAsync(employee, csrf, target, raceTable);
        }
        var a = RaceAsync(client, token, first);
        var b = RaceAsync(competitor, competitorToken, second);
        start.SetResult();
        var outcomes = await Task.WhenAll(a, b);
        Assert(outcomes.All(result => result.Item1 == HttpStatusCode.OK) &&
            outcomes.Count(result => result.Item2) == 1 &&
            await db.tblBooking.CountAsync(x => x.IdTable == raceTable.IdTable && x.isActive) == 1,
            "two concurrent employees leave exactly one occupying Booking");

    }

    private static async Task<HttpClient> LoginAsync(string url, int userId)
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() })
            { BaseAddress = new Uri(url) };
        using var response = await client.GetAsync("/__checks/login/" + userId);
        return client;
    }

    private static async Task<string> TokenAsync(HttpClient client)
    {
        var html = await client.GetStringAsync("/Admin/Menu");
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return token.Length > 0 ? WebUtility.HtmlDecode(token) : throw new Exception("Missing antiforgery token.");
    }

    private static async Task<(HttpStatusCode, bool)> AssignAsync(HttpClient client, string token,
        tblBooking booking, tblTable table)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["BookingId"] = booking.IdBooking.ToString(),
            ["TableId"] = table.IdTable.ToString()
        });
        using var response = await client.PostAsync("/Admin/Bookings/AssignTable", form);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, body.RootElement.GetProperty("success").GetBoolean());
    }

    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception("ASSIGNTABLE HTTP FAIL: " + name);
        Console.WriteLine("ASSIGNTABLE HTTP PASS: " + name);
    }
}
