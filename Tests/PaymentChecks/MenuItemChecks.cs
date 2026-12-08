using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

internal static class MenuItemChecks
{
    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception($"MenuItem check failed: {name}");
        Console.WriteLine($"MENUITEM PASS: {name}");
    }

    private static async Task<string> Snapshot(KDContext db)
    {
        async Task<object[]> Rows<T>() where T : class => (await db.Set<T>().AsNoTracking().ToListAsync())
            .Select(row => (object)db.Entry(row).Properties.OrderBy(p => p.Metadata.Name)
                .ToDictionary(p => p.Metadata.Name, p => p.CurrentValue)).ToArray();
        return JsonSerializer.Serialize(new {
            Items = await Rows<tblMenuItem>(), Orders = await Rows<tblOrder>(), Details = await Rows<tblOrder_detail>(),
            Reviews = await Rows<tblMenuReview>(), Bookings = await Rows<tblBooking>(), Cards = await Rows<tblMembershipCard>(),
            Points = await Rows<tblPointHistory>(), Payments = await Rows<tblMomoPayment>() });
    }

    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        var db = fixture.Db;
        db.ChangeTracker.Clear();
        db.tblRolePermission.Add(new tblRolePermission { IdRole = 2, PermissionKey = PermissionKeys.MenuCatalog, IsAllowed = true });
        var removable = new tblMenuItem { IdCategory = 1, Title = "Unreferenced test dish", Price = 10000, IsActive = true };
        var stateItem = new tblMenuItem { IdCategory = 1, Title = "State test dish", Price = 20000, IsActive = true };
        var reviewed = new tblMenuItem { IdCategory = 1, Title = "Reviewed test dish", Price = 30000, IsActive = true };
        foreach (var item in new[] { removable, stateItem, reviewed })
        {
            item.CreatedDate = DateTime.Now;
            item.ModifiedDate = item.CreatedDate;
        }
        db.AddRange(removable, stateItem, reviewed); await db.SaveChangesAsync();
        db.tblMenuReview.Add(new tblMenuReview { IdMenuItem = reviewed.IdMenuItem, Name = "Test review", Detail = "Keep review history" });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        HttpClient Client() => new(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false })
        { BaseAddress = new Uri(url) };
        using var admin = Client(); using var anonymous = Client(); using var customer = Client();
        await admin.GetAsync("/__checks/login/3"); await customer.GetAsync("/__checks/login/1");
        var htmlResponse = await admin.GetAsync("/Admin/MenuItem");
        Assert(htmlResponse.StatusCode == HttpStatusCode.OK, "production MenuItem Index renders");
        var html = await htmlResponse.Content.ReadAsStringAsync();
        (string Action, Dictionary<string, string> Fields) Form(string action, int id)
        {
            var expected = $"/Admin/MenuItem/{action}/{id}";
            var match = Regex.Matches(html, "<form\\b(?<attrs>[^>]*)>(?<body>[\\s\\S]*?)</form>")
                .Single(m => m.Groups["attrs"].Value.Contains($"action=\"{expected}\""));
            var attrs = match.Groups["attrs"].Value;
            Assert(attrs.Contains("method=\"post\""), $"rendered {action} uses POST with original route");
            var fields = Regex.Matches(match.Groups["body"].Value, "name=\"([^\"]+)\"[^>]*value=\"([^\"]*)\"")
                .ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));
            Assert(fields.ContainsKey("__RequestVerificationToken"), $"rendered {action} contains antiforgery token");
            if (action == "Delete") Assert(attrs.Contains("onsubmit=") && attrs.Contains("confirm("), "Delete retains confirmation");
            return (expected, fields);
        }
        var delete = Form("Delete", removable.IdMenuItem); var state = Form("IsActive", stateItem.IdMenuItem);
        Assert(state.Fields["isActive"] == "false", "active dish form submits explicit false target");
        var before = await Snapshot(db);
        async Task Unchanged(string name) => Assert(before == await Snapshot(db), name);
        foreach (var form in new[] { delete, state })
        {
            using var response = await admin.GetAsync(form.Action);
            Assert(response.StatusCode == HttpStatusCode.MethodNotAllowed, $"GET {form.Action} rejected");
            await Unchanged("GET changes no dish or history rows");
            var fields = new Dictionary<string, string>(form.Fields); fields.Remove("__RequestVerificationToken");
            using var missing = await admin.PostAsync(form.Action, new FormUrlEncodedContent(fields));
            Assert(missing.StatusCode == HttpStatusCode.BadRequest, "POST without token rejected");
            await Unchanged("missing token changes no rows");
            fields["__RequestVerificationToken"] = "invalid";
            using var invalid = await admin.PostAsync(form.Action, new FormUrlEncodedContent(fields));
            Assert(invalid.StatusCode == HttpStatusCode.BadRequest, "POST invalid token rejected");
            await Unchanged("invalid token changes no rows");
            foreach (var client in new[] { anonymous, customer })
            {
                using var denied = await client.PostAsync(form.Action, new FormUrlEncodedContent(form.Fields));
                Assert(denied.StatusCode == HttpStatusCode.Redirect, "anonymous/Customer POST blocked by authorization");
                await Unchanged("unauthorized POST changes no rows");
            }
        }
        var permission = await db.tblRolePermission.SingleAsync(p => p.IdRole == 2 && p.PermissionKey == PermissionKeys.MenuCatalog);
        permission.IsAllowed = false; await db.SaveChangesAsync();
        foreach (var form in new[] { delete, state })
        {
            using var denied = await admin.PostAsync(form.Action, new FormUrlEncodedContent(form.Fields));
            Assert(denied.StatusCode == HttpStatusCode.Redirect, "Admin denied MenuCatalog cannot POST");
            await Unchanged("permission denial changes no business rows");
        }
        permission.IsAllowed = true; await db.SaveChangesAsync();
        foreach (var target in new string?[] { null, "not-a-boolean" })
        {
            var fields = new Dictionary<string, string>(state.Fields); fields.Remove("isActive");
            if (target != null) fields["isActive"] = target;
            using var invalid = await admin.PostAsync(state.Action, new FormUrlEncodedContent(fields));
            Assert(invalid.StatusCode == HttpStatusCode.BadRequest, "missing/invalid target fails closed");
            await Unchanged("invalid target changes no rows");
        }
        using (var success = await admin.PostAsync(state.Action, new FormUrlEncodedContent(state.Fields)))
            Assert(success.StatusCode == HttpStatusCode.Redirect && success.Headers.Location?.ToString() == "/Admin/MenuItem", "valid state POST redirects to Index");
        Assert(!await db.tblMenuItem.AsNoTracking().Where(i => i.IdMenuItem == stateItem.IdMenuItem).Select(i => i.IsActive).SingleAsync(), "POST sets false target");
        before = await Snapshot(db);
        using (var repeat = await admin.PostAsync(state.Action, new FormUrlEncodedContent(state.Fields)))
            Assert(repeat.StatusCode == HttpStatusCode.Redirect, "identical state POST can be retried");
        await Unchanged("retry preserves exact dish and history state");
        state.Fields["isActive"] = "true";
        using (var success = await admin.PostAsync(state.Action, new FormUrlEncodedContent(state.Fields)))
            Assert(success.StatusCode == HttpStatusCode.Redirect, "true target accepted");
        Assert(await db.tblMenuItem.AsNoTracking().Where(i => i.IdMenuItem == stateItem.IdMenuItem).Select(i => i.IsActive).SingleAsync(), "POST sets true target");
        before = await Snapshot(db);
        using (var repeat = await admin.PostAsync(state.Action, new FormUrlEncodedContent(state.Fields)))
            Assert(repeat.StatusCode == HttpStatusCode.Redirect, "true target retry accepted");
        await Unchanged("true retry does not toggle");
        // Baseline behavior is a DB exception (500), not a cascade or removal of historical FK values.
        foreach (var referencedId in new[] { 1, reviewed.IdMenuItem })
        {
            var form = Form("Delete", referencedId);
            using var referenced = await admin.PostAsync(form.Action, new FormUrlEncodedContent(form.Fields));
            Assert(referenced.StatusCode == HttpStatusCode.InternalServerError, "referenced Delete retains existing FK error behavior");
            await Unchanged("referenced dish, order/detail/review and payment history remain unchanged");
        }
        using (var success = await admin.PostAsync(delete.Action, new FormUrlEncodedContent(delete.Fields)))
            Assert(success.StatusCode == HttpStatusCode.Redirect && success.Headers.Location?.ToString() == "/Admin/MenuItem", "valid Delete redirects to Index");
        Assert(!await db.tblMenuItem.AnyAsync(i => i.IdMenuItem == removable.IdMenuItem), "valid Delete removes unreferenced dish");
        // Restore the one intentionally deleted fake row only to compare every scalar of the rest of the database.
        // SQLite permits explicit PK values; no production data/configuration is involved.
        db.ChangeTracker.Clear(); db.tblMenuItem.Add(removable); await db.SaveChangesAsync();
        await Unchanged("successful Delete affected no other dish or history row");
        Console.WriteLine("Completed MenuItem HTTP checks: all 11 required scenarios covered with database comparisons.");
    }

    public static async Task RunSqlAsync(DbContextOptions<KDContext> options)
    {
        await using var db = new KDContext(options);
        var category = new tblMenuCategory { Title = "SQL MenuItem test" };
        var referenced = new tblMenuItem { Category = category, Title = "Referenced", Price = 10000 };
        var reviewed = new tblMenuItem { Category = category, Title = "Reviewed", Price = 10000 };
        var free = new tblMenuItem { Category = category, Title = "Free", Price = 10000 };
        var order = new tblOrder { OrderDate = DateTime.Now, TotalAmount = 10000, PaymentTime = DateTime.Now, PaymentMethod = "test" };
        db.AddRange(new tblOrder_detail { MenuItem = referenced, Order = order, Quantity = 1, PriceSale = 10000, Amount = 10000 },
            new tblMenuReview { MenuItem = reviewed, Name = "Test", Detail = "Preserve" }, free);
        await db.SaveChangesAsync();
        var before = await Snapshot(db);
        foreach (var id in new[] { referenced.IdMenuItem, reviewed.IdMenuItem })
        {
            await using var independent = new KDContext(options);
            var controller = new MenuItemController(NullLogger<MenuItemController>.Instance, independent);
            var rejected = false;
            try { controller.Delete(id); }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 547 }) { rejected = true; }
            Assert(rejected && before == await Snapshot(db), "SQL Server FK blocks referenced Delete; all dish/history scalars preserved");
        }
        await using (var independent = new KDContext(options))
        {
            var controller = new MenuItemController(NullLogger<MenuItemController>.Instance, independent)
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
            Assert(controller.IsActive(free.IdMenuItem, false) is RedirectToActionResult, "SQL false target accepted");
            before = await Snapshot(db);
            controller.IsActive(free.IdMenuItem, false);
            Assert(before == await Snapshot(db), "SQL repeated false target preserves all state");
            controller.Delete(free.IdMenuItem);
            Assert(!await db.tblMenuItem.AnyAsync(i => i.IdMenuItem == free.IdMenuItem), "SQL unreferenced dish deletion succeeds");
        }
        Console.WriteLine("Completed MenuItem SQL checks (controller logic/constraints only; HTTP filters tested separately).");
    }
}
