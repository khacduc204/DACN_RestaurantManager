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

internal static class MenuChecks
{
    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception($"Menu check failed: {name}");
        Console.WriteLine($"MENU PASS: {name}");
    }

    private static async Task<string> Snapshot(KDContext db, int? excludeMenu = null)
    {
        object Scalars<T>(T row) where T : class => db.Entry(row).Properties.OrderBy(p => p.Metadata.Name)
            .ToDictionary(p => p.Metadata.Name, p => p.CurrentValue);
        async Task<object[]> Rows<T>() where T : class => (await db.Set<T>().AsNoTracking().ToListAsync()).Select(Scalars).ToArray();
        return JsonSerializer.Serialize(new {
            Menus = (await db.tblMenu.AsNoTracking().Where(m => !excludeMenu.HasValue || m.IdMenu != excludeMenu.Value).ToListAsync()).Select(Scalars).ToArray(),
            Items = await Rows<tblMenuItem>(), Categories = await Rows<tblMenuCategory>(), Orders = await Rows<tblOrder>(),
            Details = await Rows<tblOrder_detail>(), Reviews = await Rows<tblMenuReview>(), Bookings = await Rows<tblBooking>(),
            Cards = await Rows<tblMembershipCard>(), Points = await Rows<tblPointHistory>(), Payments = await Rows<tblMomoPayment>() });
    }

    private static void CheckModel(KDContext db)
    {
        var menu = db.Model.FindEntityType(typeof(tblMenu))!;
        Assert(!menu.GetForeignKeys().Any() && !menu.GetReferencingForeignKeys().Any(),
            "actual EF model has no Menu FK, self-reference or MenuItem relationship");
        Assert(db.Model.FindEntityType(typeof(tblMenuItem))!.GetForeignKeys()
            .Any(fk => fk.PrincipalEntityType.ClrType == typeof(tblMenuCategory)), "MenuItem belongs to MenuCategory, not Menu");
    }

    // Deliberately synthetic FK in the disposable test database, NOT an application relationship.
    // Exercises existing SaveChanges failure behavior without claiming production Menu has this FK.
    private static async Task AddTestReference(KDContext db, int menuId)
    {
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE [MenuAuditReference] ([Id] int NOT NULL PRIMARY KEY, [IdMenu] int NOT NULL REFERENCES [tblMenu]([IdMenu]) ON DELETE NO ACTION)");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO [MenuAuditReference] ([Id], [IdMenu]) VALUES (1, {menuId})");
    }

    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        var db = fixture.Db;
        db.ChangeTracker.Clear(); CheckModel(db);
        db.tblRolePermission.Add(new tblRolePermission { IdRole = 2, PermissionKey = PermissionKeys.MenuStructure, IsAllowed = true });
        var free = new tblMenu { Title = "Free menu", IsActive = true };
        var parent = new tblMenu { Title = "Parent menu", IsActive = true };
        var state = new tblMenu { Title = "State menu", IsActive = true };
        var blocked = new tblMenu { Title = "Synthetic FK test menu", IsActive = true };
        db.AddRange(free, parent, state, blocked); await db.SaveChangesAsync();
        var child = new tblMenu { Title = "Child menu", ParentId = parent.IdMenu, IsActive = true };
        db.Add(child); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await AddTestReference(db, blocked.IdMenu);
        HttpClient Client() => new(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false })
        { BaseAddress = new Uri(url) };
        using var admin = Client(); using var customer = Client(); using var anonymous = Client();
        await admin.GetAsync("/__checks/login/3"); await customer.GetAsync("/__checks/login/1");
        using var index = await admin.GetAsync("/Admin/Menu");
        Assert(index.StatusCode == HttpStatusCode.OK, "production Menu Index renders");
        var html = await index.Content.ReadAsStringAsync();
        Assert(!html.Contains("/Admin/Menu/IsActive"), "no IsActive UI was introduced");
        (string Path, Dictionary<string, string> Fields) DeleteForm(int id)
        {
            var path = $"/Admin/Menu/Delete/{id}";
            var form = Regex.Matches(html, "<form\\b(?<attrs>[^>]*)>(?<body>[\\s\\S]*?)</form>")
                .Single(m => m.Groups["attrs"].Value.Contains($"action=\"{path}\""));
            Assert(form.Groups["attrs"].Value.Contains("method=\"post\"") && form.Groups["attrs"].Value.Contains("confirm("),
                "Delete form keeps route and confirmation, uses POST");
            var fields = Regex.Matches(form.Groups["body"].Value, "name=\"([^\"]+)\"[^>]*value=\"([^\"]*)\"")
                .ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));
            Assert(fields.ContainsKey("__RequestVerificationToken"), "rendered Delete contains antiforgery token");
            return (path, fields);
        }
        var delete = DeleteForm(free.IdMenu);
        // IsActive has no UI caller; exercise the endpoint contract explicitly using the same user's token.
        var active = (Path: $"/Admin/Menu/IsActive/{state.IdMenu}", Fields: new Dictionary<string, string>(delete.Fields) { ["isActive"] = "false" });
        var before = await Snapshot(db);
        async Task Unchanged(string name) => Assert(before == await Snapshot(db), name);
        foreach (var form in new[] { delete, active })
        {
            using var get = await admin.GetAsync(form.Path);
            Assert(get.StatusCode == HttpStatusCode.MethodNotAllowed, "GET mutation rejected with 405");
            await Unchanged("GET leaves all menu, item and historical scalars unchanged");
            var fields = new Dictionary<string, string>(form.Fields); fields.Remove("__RequestVerificationToken");
            using var missing = await admin.PostAsync(form.Path, new FormUrlEncodedContent(fields));
            Assert(missing.StatusCode == HttpStatusCode.BadRequest, "POST missing token rejected"); await Unchanged("missing token writes nothing");
            fields["__RequestVerificationToken"] = "invalid";
            using var invalid = await admin.PostAsync(form.Path, new FormUrlEncodedContent(fields));
            Assert(invalid.StatusCode == HttpStatusCode.BadRequest, "POST invalid token rejected"); await Unchanged("invalid token writes nothing");
            foreach (var client in new[] { anonymous, customer })
            {
                using var denied = await client.PostAsync(form.Path, new FormUrlEncodedContent(form.Fields));
                Assert(denied.StatusCode == HttpStatusCode.Redirect, "anonymous/Customer cannot mutate Menu"); await Unchanged("authorization denial writes nothing");
            }
        }
        var permission = await db.tblRolePermission.SingleAsync(p => p.IdRole == 2 && p.PermissionKey == PermissionKeys.MenuStructure);
        permission.IsAllowed = false; await db.SaveChangesAsync();
        foreach (var form in new[] { delete, active })
        {
            using var denied = await admin.PostAsync(form.Path, new FormUrlEncodedContent(form.Fields));
            Assert(denied.StatusCode == HttpStatusCode.Redirect, "Admin denied MenuStructure cannot mutate Menu"); await Unchanged("permission denial writes nothing");
        }
        permission.IsAllowed = true; await db.SaveChangesAsync();
        foreach (var target in new string?[] { null, "invalid" })
        {
            var fields = new Dictionary<string, string>(active.Fields); fields.Remove("isActive");
            if (target != null) fields["isActive"] = target;
            using var response = await admin.PostAsync(active.Path, new FormUrlEncodedContent(fields));
            Assert(response.StatusCode == HttpStatusCode.BadRequest, "missing/invalid target rejected"); await Unchanged("bad target writes nothing");
        }
        foreach (var target in new[] { "false", "true" })
        {
            active.Fields["isActive"] = target;
            using var response = await admin.PostAsync(active.Path, new FormUrlEncodedContent(active.Fields));
            Assert(response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location?.ToString() == "/Admin/Menu", "valid IsActive redirects to Menu Index");
            Assert(await db.tblMenu.AsNoTracking().Where(m => m.IdMenu == state.IdMenu).Select(m => m.IsActive).SingleAsync() == bool.Parse(target), "explicit target persisted");
            before = await Snapshot(db);
            using var retry = await admin.PostAsync(active.Path, new FormUrlEncodedContent(active.Fields));
            Assert(retry.StatusCode == HttpStatusCode.Redirect, "identical target retry accepted"); await Unchanged("retry preserves exact snapshot");
        }
        before = await Snapshot(db);
        var protectedForm = DeleteForm(blocked.IdMenu);
        using (var failed = await admin.PostAsync(protectedForm.Path, new FormUrlEncodedContent(protectedForm.Fields)))
            Assert(failed.StatusCode == HttpStatusCode.InternalServerError, "synthetic FK retains existing DB-error behavior");
        await Unchanged("failed Delete keeps all menu/item/history data");
        Assert(await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM [MenuAuditReference]").SingleAsync() == 1,
            "failed Delete keeps synthetic reference row");
        foreach (var id in new[] { free.IdMenu, parent.IdMenu, child.IdMenu })
        {
            var expected = await Snapshot(db, id);
            var form = DeleteForm(id);
            using var response = await admin.PostAsync(form.Path, new FormUrlEncodedContent(form.Fields));
            Assert(response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location?.ToString() == "/Admin/Menu", "valid Delete redirects to Menu Index");
            Assert(!await db.tblMenu.AnyAsync(m => m.IdMenu == id) && expected == await Snapshot(db), "only selected Menu removed; items/categories/history and other menus unchanged");
            if (id == parent.IdMenu)
                Assert(await db.tblMenu.AnyAsync(m => m.IdMenu == child.IdMenu && m.ParentId == parent.IdMenu),
                    "existing scalar ParentId policy retained: child survives parent deletion without rewriting ParentId");
        }
        Console.WriteLine("Completed Menu HTTP checks; no actual MenuItem-to-Menu FK exists, synthetic FK scenario is explicitly separate.");
    }

    public static async Task RunSqlAsync(DbContextOptions<KDContext> options)
    {
        await using var db = new KDContext(options); CheckModel(db);
        Assert(await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM sys.foreign_keys WHERE referenced_object_id = OBJECT_ID(N'dbo.tblMenu') OR parent_object_id = OBJECT_ID(N'dbo.tblMenu')").SingleAsync() == 0,
            "SQL schema created from model has no Menu FK or self-FK");
        var category = new tblMenuCategory { Title = "Independent category" };
        var item = new tblMenuItem { Category = category, Title = "Historical dish", Price = 10000 };
        var order = new tblOrder { OrderDate = DateTime.Now, TotalAmount = 10000, PaymentTime = DateTime.Now };
        db.Add(new tblOrder_detail { MenuItem = item, Order = order, Quantity = 1, PriceSale = 10000, Amount = 10000 });
        var parent = new tblMenu { Title = "Parent", IsActive = true };
        var blocked = new tblMenu { Title = "Synthetic reference", IsActive = true };
        var state = new tblMenu { Title = "State", IsActive = true };
        db.AddRange(parent, blocked, state); await db.SaveChangesAsync();
        var child = new tblMenu { Title = "Child", ParentId = parent.IdMenu, IsActive = true };
        db.Add(child); await db.SaveChangesAsync();
        await AddTestReference(db, blocked.IdMenu);
        await using (var independent = new KDContext(options))
        {
            var controller = new MenuController(NullLogger<MenuController>.Instance, independent)
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
            controller.IsActive(state.IdMenu, false);
            var before = await Snapshot(db); controller.IsActive(state.IdMenu, false);
            Assert(before == await Snapshot(db), "SQL repeated false target preserves all data");
        }
        var expected = await Snapshot(db);
        await using (var independent = new KDContext(options))
        {
            var controller = new MenuController(NullLogger<MenuController>.Instance, independent);
            var rejected = false;
            try { controller.Delete(blocked.IdMenu); }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 547 }) { rejected = true; }
            Assert(rejected && expected == await Snapshot(db), "SQL synthetic NO ACTION FK rejects Delete with error 547; all history preserved");
            Assert(await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM [MenuAuditReference]").SingleAsync() == 1, "SQL synthetic reference preserved");
        }
        foreach (var id in new[] { parent.IdMenu, child.IdMenu })
        {
            expected = await Snapshot(db, id);
            await using var independent = new KDContext(options);
            new MenuController(NullLogger<MenuController>.Instance, independent).Delete(id);
            Assert(!await db.tblMenu.AnyAsync(m => m.IdMenu == id) && expected == await Snapshot(db), "SQL Delete removes only selected Menu, preserving all items and history");
            if (id == parent.IdMenu)
                Assert(await db.tblMenu.AnyAsync(m => m.IdMenu == child.IdMenu && m.ParentId == parent.IdMenu), "SQL child survives parent Delete with original scalar ParentId");
        }
        Console.WriteLine("Completed Menu SQL checks: actual model metadata plus explicitly synthetic FK fault case.");
    }
}
