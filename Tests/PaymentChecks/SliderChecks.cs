using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

internal static class SliderChecks
{
    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception($"Slider check failed: {name}");
        Console.WriteLine($"SLIDER PASS: {name}");
    }

    private sealed class FixtureImage : IDisposable
    {
        private readonly string path;
        private readonly Dictionary<string, string> originals;
        public string Url { get; }
        public FixtureImage()
        {
            var root = Path.GetFullPath("wwwroot/assets/img/slider");
            var workspace = Path.GetFullPath(".") + Path.DirectorySeparatorChar;
            if (!root.StartsWith(workspace, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(root))
                throw new Exception("Expected existing workspace slider directory.");
            var name = $"paymentchecks-slider-{Guid.NewGuid():N}.png";
            path = Path.Combine(root, name);
            Url = "/assets/img/slider/" + name;
            // One test-owned PNG in the actual upload directory; never overwrite a user's image.
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                stream.Write(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j8V8AAAAASUVORK5CYII="));
            originals = Directory.EnumerateFiles(root).ToDictionary(p => p, p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
        }
        public bool Unchanged() => originals.All(p => File.Exists(p.Key) &&
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p.Key))) == p.Value);
        public void Dispose() { File.Delete(path); } // Only the unique file created by this fixture.
    }

    private static async Task<string> Snapshot(KDContext db, int? excludeSlider = null)
    {
        object Scalars<T>(T row) where T : class => db.Entry(row).Properties.OrderBy(p => p.Metadata.Name)
            .ToDictionary(p => p.Metadata.Name, p => p.CurrentValue);
        async Task<object[]> Rows<T>() where T : class => (await db.Set<T>().AsNoTracking().ToListAsync()).Select(Scalars).ToArray();
        return JsonSerializer.Serialize(new {
            Sliders = (await db.tblSlider.AsNoTracking().Where(s => !excludeSlider.HasValue || s.IdSlider != excludeSlider.Value).ToListAsync()).Select(Scalars).ToArray(),
            Menus = await Rows<tblMenu>(), Categories = await Rows<tblMenuCategory>(), Items = await Rows<tblMenuItem>(),
            Orders = await Rows<tblOrder>(), Details = await Rows<tblOrder_detail>(), Bookings = await Rows<tblBooking>(),
            Reviews = await Rows<tblMenuReview>(), Cards = await Rows<tblMembershipCard>(), Points = await Rows<tblPointHistory>(), Payments = await Rows<tblMomoPayment>() });
    }

    private static void CheckModel(KDContext db)
    {
        var model = db.Model.FindEntityType(typeof(tblSlider))!;
        Assert(!model.GetForeignKeys().Any() && !model.GetReferencingForeignKeys().Any(), "actual Slider model has no incoming or outgoing FK; no FK fault scenario fabricated");
    }

    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        using var image = new FixtureImage();
        var db = fixture.Db; db.ChangeTracker.Clear(); CheckModel(db);
        db.tblRolePermission.Add(new tblRolePermission { IdRole = 2, PermissionKey = PermissionKeys.SliderManagement, IsAllowed = true });
        var target = new tblSlider { Title = "HTTP slider", ImagePath = image.Url, IsActive = true, CreatedDate = DateTime.Now };
        var shared = new tblSlider { Title = "Shared image slider", ImagePath = image.Url, IsActive = true, CreatedDate = DateTime.Now };
        db.AddRange(target, shared);
        // A separate fake business entity shares this path as well.
        (await db.tblMenuItem.SingleAsync(i => i.IdMenuItem == 1)).Image = image.Url;
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        HttpClient Client() => new(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false })
        { BaseAddress = new Uri(url) };
        using var admin = Client(); using var customer = Client(); using var anonymous = Client();
        await admin.GetAsync("/__checks/login/3"); await customer.GetAsync("/__checks/login/1");
        using var index = await admin.GetAsync("/Admin/Slider");
        Assert(index.StatusCode == HttpStatusCode.OK, "production Razor Slider Index renders");
        var html = await index.Content.ReadAsStringAsync();
        (string Path, Dictionary<string, string> Fields) Form(string action)
        {
            var path = $"/Admin/Slider/{action}/{target.IdSlider}";
            var form = Regex.Matches(html, "<form\\b(?<attrs>[^>]*)>(?<body>[\\s\\S]*?)</form>")
                .Single(m => m.Groups["attrs"].Value.Contains($"action=\"{path}\""));
            Assert(form.Groups["attrs"].Value.Contains("method=\"post\""), $"rendered {action} uses POST and original route");
            var fields = Regex.Matches(form.Groups["body"].Value, "name=\"([^\"]+)\"[^>]*value=\"([^\"]*)\"")
                .ToDictionary(m => WebUtility.HtmlDecode(m.Groups[1].Value), m => WebUtility.HtmlDecode(m.Groups[2].Value));
            Assert(fields.ContainsKey("__RequestVerificationToken"), $"rendered {action} contains token");
            if (action == "Delete") Assert(form.Groups["attrs"].Value.Contains("confirm("), "Delete retains confirmation");
            return (path, fields);
        }
        var delete = Form("Delete"); var active = Form("IsActive");
        Assert(active.Fields["isActive"] == "false", "active Slider form submits explicit false target");
        var before = await Snapshot(db);
        async Task Unchanged(string name) => Assert(before == await Snapshot(db) && image.Unchanged(), name);
        foreach (var form in new[] { delete, active })
        {
            using var get = await admin.GetAsync(form.Path);
            Assert(get.StatusCode == HttpStatusCode.MethodNotAllowed, "GET mutation returns 405"); await Unchanged("GET changes no database or physical image data");
            var fields = new Dictionary<string, string>(form.Fields); fields.Remove("__RequestVerificationToken");
            using var missing = await admin.PostAsync(form.Path, new FormUrlEncodedContent(fields));
            Assert(missing.StatusCode == HttpStatusCode.BadRequest, "missing token returns 400"); await Unchanged("missing token writes nothing");
            fields["__RequestVerificationToken"] = "invalid";
            using var invalid = await admin.PostAsync(form.Path, new FormUrlEncodedContent(fields));
            Assert(invalid.StatusCode == HttpStatusCode.BadRequest, "invalid token returns 400"); await Unchanged("invalid token writes nothing");
            foreach (var client in new[] { anonymous, customer })
            {
                using var denied = await client.PostAsync(form.Path, new FormUrlEncodedContent(form.Fields));
                Assert(denied.StatusCode == HttpStatusCode.Redirect, "anonymous/Customer mutation denied"); await Unchanged("unauthorized request writes nothing");
            }
        }
        var permission = await db.tblRolePermission.SingleAsync(p => p.IdRole == 2 && p.PermissionKey == PermissionKeys.SliderManagement);
        permission.IsAllowed = false; await db.SaveChangesAsync();
        foreach (var form in new[] { delete, active })
        {
            using var denied = await admin.PostAsync(form.Path, new FormUrlEncodedContent(form.Fields));
            Assert(denied.StatusCode == HttpStatusCode.Redirect, "Admin denied SliderManagement cannot mutate"); await Unchanged("permission denial preserves database and images");
        }
        permission.IsAllowed = true; await db.SaveChangesAsync();
        foreach (var value in new string?[] { null, "not-a-boolean" })
        {
            var fields = new Dictionary<string, string>(active.Fields); fields.Remove("isActive");
            if (value != null) fields["isActive"] = value;
            using var invalid = await admin.PostAsync(active.Path, new FormUrlEncodedContent(fields));
            Assert(invalid.StatusCode == HttpStatusCode.BadRequest, "missing or binding-invalid target returns 400"); await Unchanged("bad target writes nothing");
        }
        foreach (var value in new[] { "false", "true" })
        {
            active.Fields["isActive"] = value;
            var others = await Snapshot(db, target.IdSlider);
            using var response = await admin.PostAsync(active.Path, new FormUrlEncodedContent(active.Fields));
            Assert(response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location?.ToString() == "/Admin/Slider", "valid target redirects to Slider Index");
            var stored = await db.tblSlider.AsNoTracking().SingleAsync(s => s.IdSlider == target.IdSlider);
            Assert(stored.IsActive == bool.Parse(value) && stored.ImagePath == image.Url && image.Unchanged() && others == await Snapshot(db, target.IdSlider),
                "target true/false persists without changing other rows or image paths/files");
            before = await Snapshot(db);
            using var retry = await admin.PostAsync(active.Path, new FormUrlEncodedContent(active.Fields));
            Assert(retry.StatusCode == HttpStatusCode.Redirect, "identical target retry accepted"); await Unchanged("retry preserves exact database snapshot and images");
        }
        var expected = await Snapshot(db, target.IdSlider);
        using (var response = await admin.PostAsync(delete.Path, new FormUrlEncodedContent(delete.Fields)))
            Assert(response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location?.ToString() == "/Admin/Slider", "valid Delete redirects to Slider Index");
        Assert(!await db.tblSlider.AnyAsync(s => s.IdSlider == target.IdSlider) && expected == await Snapshot(db), "Delete removes only selected Slider, preserving every other business scalar");
        Assert(image.Unchanged() && await db.tblSlider.AnyAsync(s => s.IdSlider == shared.IdSlider && s.ImagePath == image.Url) &&
            await db.tblMenuItem.AnyAsync(i => i.IdMenuItem == 1 && i.Image == image.Url), "physical PNG still exists with identical SHA256; shared Slider and MenuItem paths retained");
        Console.WriteLine("Completed Slider HTTP checks with real temporary image and unchanged existing image hashes; fixture removes only its own PNG afterward.");
    }

    public static async Task RunSqlAsync(DbContextOptions<KDContext> options)
    {
        using var image = new FixtureImage();
        await using var db = new KDContext(options); CheckModel(db);
        Assert(await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM sys.foreign_keys WHERE referenced_object_id = OBJECT_ID(N'dbo.tblSlider') OR parent_object_id = OBJECT_ID(N'dbo.tblSlider')").SingleAsync() == 0,
            "SQL schema from model has no Slider FK; FK rejection test is not applicable");
        var target = new tblSlider { Title = "SQL Slider", ImagePath = image.Url, IsActive = true, CreatedDate = DateTime.Now };
        var shared = new tblSlider { Title = "SQL shared image", ImagePath = image.Url, IsActive = true, CreatedDate = DateTime.Now };
        db.AddRange(target, shared); await db.SaveChangesAsync();
        await using var independent = new KDContext(options);
        var http = new DefaultHttpContext();
        var controller = new SliderController(NullLogger<SliderController>.Instance, independent)
        { ControllerContext = new ControllerContext { HttpContext = http }, TempData = new TempDataDictionary(http, new MemoryTempData()) };
        foreach (var value in new[] { false, true })
        {
            controller.IsActive(target.IdSlider, value);
            Assert((await db.tblSlider.AsNoTracking().SingleAsync(s => s.IdSlider == target.IdSlider)).IsActive == value && image.Unchanged(), "SQL explicit target persisted and physical images preserved");
            var before = await Snapshot(db); controller.IsActive(target.IdSlider, value);
            Assert(before == await Snapshot(db) && image.Unchanged(), "SQL identical target retry is stable");
        }
        var expected = await Snapshot(db, target.IdSlider); controller.Delete(target.IdSlider);
        Assert(!await db.tblSlider.AnyAsync(s => s.IdSlider == target.IdSlider) && expected == await Snapshot(db), "SQL Delete removes only selected Slider");
        Assert(image.Unchanged() && await db.tblSlider.AnyAsync(s => s.IdSlider == shared.IdSlider && s.ImagePath == image.Url), "SQL Delete leaves physical shared PNG and other Slider path intact");
        Console.WriteLine("Completed Slider SQL checks (action/constraints only; HTTP authentication/filters verified separately).");
    }
}
