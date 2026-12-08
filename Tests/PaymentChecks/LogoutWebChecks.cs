using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

// Real Login, AddToCart, PlaceOrder, Checkout, ConfirmPayment, ReconcilePayment and Logout.
// Uses only WebChecks' disposable SQLite database and loopback MVC host.
internal static class LogoutWebChecks
{
    public static async Task RunAsync(string url, Fixture fixture)
    {
        var count = 0;
        void Expect(bool condition, string name)
        {
            if (!condition) throw new Exception($"Logout HTTP check failed: {name}");
            Console.WriteLine($"LOGOUT HTTP PASS {++count}: {name}");
        }
        HttpClient Client() => new(new HttpClientHandler
        { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = new Uri(url) };
        async Task<string> Token(HttpClient client, string path)
        {
            using var response = await client.GetAsync(path);
            if (response.StatusCode != HttpStatusCode.OK) throw new Exception($"Cannot get token from {path}: {response.StatusCode}");
            var match = Regex.Match(await response.Content.ReadAsStringAsync(), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
            if (!match.Success) throw new Exception("Missing antiforgery token.");
            return WebUtility.HtmlDecode(match.Groups[1].Value);
        }
        async Task<HttpResponseMessage> Post(HttpClient client, string path, string tokenPath, Dictionary<string, string>? fields = null)
        {
            fields ??= new();
            fields["__RequestVerificationToken"] = await Token(client, tokenPath);
            return await client.PostAsync(path, new FormUrlEncodedContent(fields));
        }
        async Task Login(HttpClient client, int id)
        {
            using var response = await Post(client, "/Account/Login", "/Account/Login", new()
            { ["UserName"] = id == 1 ? "test-owner" : "test-other", ["Password"] = "Logout-check-only!42" });
            Expect(response.StatusCode == HttpStatusCode.Redirect, $"User {id} signs in through production Login");
        }
        async Task<int> CreateOrder(HttpClient client, string tokenPath)
        {
            using var add = await client.PostAsync("/Cart/AddToCart", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["id"] = "1", ["quantity"] = "1" }));
            if (!add.IsSuccessStatusCode) throw new Exception("Cannot add test menu item.");
            using var result = await Post(client, "/Cart/PlaceOrder", tokenPath, new()
            {
                ["IdBranch"] = "1", ["BookingDate"] = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["TimeSlot"] = "Tối 17:00 - 19:00", ["NumberGuests"] = "2", ["Note"] = "Logout HTTP check",
                ["FullName"] = "HTTP guest", ["PhoneNumber"] = "0900000001", ["Email"] = "logout@example.invalid"
            });
            var match = Regex.Match(result.Headers.Location?.ToString() ?? "", "^/Cart/Checkout/(\\d+)$");
            if (result.StatusCode != HttpStatusCode.Redirect || !match.Success) throw new Exception("PlaceOrder did not create a checkout redirect.");
            return int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        async Task<object[]> Rows<TEntity>() where TEntity : class
        {
            var rows = await fixture.Db.Set<TEntity>().AsNoTracking().ToListAsync();
            return rows.Select(row => (object)fixture.Db.Entry(row).Properties
                .OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue)).ToArray();
        }
        async Task<string> Snapshot() => JsonSerializer.Serialize(new
        {
            Orders = await Rows<tblOrder>(), Details = await Rows<tblOrder_detail>(), Bookings = await Rows<tblBooking>(),
            Cards = await Rows<tblMembershipCard>(), Points = await Rows<tblPointHistory>(), Payments = await Rows<tblMomoPayment>()
        });

        await fixture.AddMenuDetail();
        foreach (var user in await fixture.Db.tblUser.Where(u => u.IdUser == 1 || u.IdUser == 2).ToListAsync())
            user.Password = new PasswordHasher<tblUser>().HashPassword(user, "Logout-check-only!42");
        await fixture.Db.SaveChangesAsync();

        using var owner = Client(); using var other = Client(); using var guest = Client(); using var outsider = Client();
        await Login(owner, 1);
        var ownerOrder = await CreateOrder(owner, "/Cart/Checkout/1");
        Expect((await owner.GetAsync($"/Cart/Checkout/{ownerOrder}")).StatusCode == HttpStatusCode.OK,
            "User 1 can view the order created through PlaceOrder");
        await Login(other, 2);
        var otherOrder = await CreateOrder(other, "/Account/Profile");
        Expect((await other.GetAsync($"/Cart/Checkout/{otherOrder}")).StatusCode == HttpStatusCode.OK,
            "User 2 can view their own existing order");
        Expect((await other.GetAsync($"/Cart/Checkout/{ownerOrder}")).StatusCode == HttpStatusCode.NotFound,
            "User 2 cannot view User 1's existing order by changing ID");
        using (var denied = await Post(other, "/Cart/ConfirmPayment", $"/Cart/Checkout/{otherOrder}", new()
        { ["id"] = ownerOrder.ToString(), ["paymentMethod"] = "BANK_TRANSFER" }))
            Expect(denied.StatusCode == HttpStatusCode.NotFound, "User 2 cannot pay User 1's order with a valid antiforgery token");

        // Simulate an already-issued account grant from before the fix; this route exists only in WebChecks.
        await owner.GetAsync("/__checks/guest-order");
        fixture.Db.ChangeTracker.Clear();
        var paid = await fixture.Db.tblOrder.SingleAsync(o => o.IdOrder == ownerOrder);
        paid.PaymentTime = new DateTime(2026, 1, 2, 3, 4, 5); paid.PaymentMethod = "Ví MoMo";
        paid.PointsEarned = 10; paid.Status = 2;
        fixture.Db.tblPointHistory.Add(new tblPointHistory { IdCard = 1, ChangeType = "Earn", Points = 10, ReferenceId = ownerOrder });
        await fixture.Db.SaveChangesAsync();
        var before = await Snapshot();
        using (var logout = await Post(owner, "/Account/Logout", $"/Cart/Checkout/{ownerOrder}"))
            Expect(logout.StatusCode == HttpStatusCode.Redirect, "production Logout accepts authenticated antiforgery POST");
        Expect(before == await Snapshot(), "Logout preserves all order/booking/detail, payment, card and point-history rows");
        Expect((await owner.GetAsync($"/Cart/Checkout/{ownerOrder}")).StatusCode == HttpStatusCode.NotFound,
            "account-created order is inaccessible after Logout with the same session");
        Expect((await owner.GetAsync("/Cart/Checkout/1")).StatusCode == HttpStatusCode.NotFound,
            "Logout revokes a legacy session grant for an account-linked order");
        using (var denied = await Post(owner, "/Cart/ConfirmPayment", "/Account/Login", new()
        { ["id"] = ownerOrder.ToString(), ["paymentMethod"] = "BANK_TRANSFER" }))
            Expect(denied.StatusCode == HttpStatusCode.NotFound, "logged-out session cannot ConfirmPayment with a fresh valid token");
        using (var denied = await Post(owner, "/Cart/ReconcilePayment", "/Account/Login", new() { ["id"] = ownerOrder.ToString() }))
            Expect(denied.StatusCode == HttpStatusCode.NotFound, "logged-out session cannot reconcile the account order");
        Expect(before == await Snapshot(), "denied post-Logout requests do not change payment or order data");

        var guestOrder = await CreateOrder(guest, "/Account/Login");
        Expect((await guest.GetAsync($"/Cart/Checkout/{guestOrder}")).StatusCode == HttpStatusCode.OK,
            "guest can access their order created through production PlaceOrder");
        Expect((await outsider.GetAsync($"/Cart/Checkout/{guestOrder}")).StatusCode == HttpStatusCode.NotFound,
            "another anonymous session cannot access the existing guest order");
        using (var denied = await Post(outsider, "/Cart/ConfirmPayment", "/Account/Login", new()
        { ["id"] = guestOrder.ToString(), ["paymentMethod"] = "BANK_TRANSFER" }))
            Expect(denied.StatusCode == HttpStatusCode.NotFound, "another guest cannot pay the existing guest order");
        await Login(guest, 1);
        Expect((await guest.GetAsync($"/Cart/Checkout/{guestOrder}")).StatusCode == HttpStatusCode.NotFound,
            "authenticated identity does not inherit the unlinked guest order");
        var mixedOrder = await CreateOrder(guest, "/Cart/Checkout/1");
        // Retain an old account grant alongside the genuine guest grant to test selective revocation.
        await guest.GetAsync("/__checks/guest-order");
        before = await Snapshot();
        using (var logout = await Post(guest, "/Account/Logout", $"/Cart/Checkout/{mixedOrder}"))
            Expect(logout.StatusCode == HttpStatusCode.Redirect, "mixed guest/account session logs out through MVC");
        Expect(before == await Snapshot(), "mixed-session Logout changes no restaurant business rows");
        Expect((await guest.GetAsync($"/Cart/Checkout/{guestOrder}")).StatusCode == HttpStatusCode.OK,
            "genuine guest order remains accessible after Login then Logout in the same session");
        Expect((await guest.GetAsync($"/Cart/Checkout/{mixedOrder}")).StatusCode == HttpStatusCode.NotFound &&
            (await guest.GetAsync("/Cart/Checkout/1")).StatusCode == HttpStatusCode.NotFound,
            "mixed session retains no new or legacy account-order access after Logout");
        using (var payment = await Post(guest, "/Cart/ConfirmPayment", $"/Cart/Checkout/{guestOrder}", new()
        { ["id"] = guestOrder.ToString(), ["paymentMethod"] = "BANK_TRANSFER" }))
            Expect(payment.StatusCode == HttpStatusCode.Redirect, "preserved guest session can still select restaurant payment");
        fixture.Db.ChangeTracker.Clear();
        Expect(!(await fixture.Db.tblOrder.SingleAsync(o => o.IdOrder == guestOrder)).PaymentTime.HasValue,
            "guest restaurant-payment selection does not mark the order paid");
        Console.WriteLine($"Completed {count} Logout lifecycle HTTP/MVC checks.");
    }
}
