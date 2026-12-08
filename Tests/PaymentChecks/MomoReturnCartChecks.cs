using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Services.Models;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

internal static class MomoReturnCartChecks
{
    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        var db = fixture.Db;
        db.ChangeTracker.Clear();
        var dish = new tblMenuItem { IdCategory = 1, Title = "Return fixture dish", IsActive = true,
            Price = 125000, CreatedDate = DateTime.UtcNow, ModifiedDate = DateTime.UtcNow };
        db.Add(dish);
        await db.SaveChangesAsync();

        using var owner = Client(url);
        using var other = Client(url);
        using var webhook = Client(url);

        async Task<MomoCallbackModel> EstablishOrderAsync(HttpClient session, int quantity)
        {
            await ChangeCartAsync(session, "AddToCart", dish.IdMenuItem, quantity);
            var cartBefore = await ReadCartAsync(session);
            Require(cartBefore.Length != 0, "AddToCart created a cart in the session");
            var formHtml = await session.GetStringAsync("/Cart");
            var match = Regex.Match(formHtml, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(match.Groups[1].Value),
                ["IdBranch"] = "1",
                ["BookingDate"] = DateTime.Today.AddDays(4).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["TimeSlot"] = "17:00",
                ["NumberGuests"] = "2",
                ["Note"] = "Return fixture",
                ["FullName"] = "Guest check",
                ["PhoneNumber"] = "0900000001",
                ["Email"] = "return-fixture@example.invalid"
            });
            using var result = await session.PostAsync("/Cart/PlaceOrder", form);
            var location = Regex.Match(result.Headers.Location?.ToString() ?? "", "^/Cart/Checkout/([0-9]+)$");
            Require(result.StatusCode == HttpStatusCode.Redirect && location.Success, "PlaceOrder redirects to created Order");
            var orderId = int.Parse(location.Groups[1].Value, CultureInfo.InvariantCulture);
            var order = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == orderId);
            var line = await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.IdOrder == orderId);
            Require(await ReadCartAsync(session) == "" && order.PaymentTime == null &&
                order.TotalAmount == dish.Price * quantity && line.Quantity == quantity && line.PriceSale == dish.Price &&
                !await db.tblMomoPayment.AnyAsync(p => p.IdOrder == orderId),
                "PlaceOrder consumes the submitted cart after commit and creates the expected unpaid Order");

            // Simulate the request snapshot ConfirmPayment would persist before calling the provider.
            // The production Return and IPN still verify the callback against this row.
            var requestKey = Guid.NewGuid().ToString("N");
            var callback = Fixture.Callback();
            callback.OrderId = requestKey;
            callback.RequestId = requestKey;
            callback.Amount = order.TotalAmount;
            callback.OrderInfo = "Return fixture payment";
            callback.TransId = 6000000000L + orderId;
            callback.Signature = Fixture.Sign(callback);
            db.Add(new tblMomoPayment
            {
                IdOrder = orderId, PartnerCode = callback.PartnerCode!, RequestId = callback.RequestId!,
                MomoOrderId = callback.OrderId!, Amount = callback.Amount!.Value, OrderTotal = order.TotalAmount!.Value,
                OrderInfo = callback.OrderInfo!, ExtraData = callback.ExtraData!, PaymentMethod = "Vi MoMo",
                State = MomoPaymentState.Pending
            });
            await db.SaveChangesAsync();
            return callback;
        }

        async Task<string> PaymentDataAsync() => string.Join("|", await RowsAsync<tblOrder>(db),
            await RowsAsync<tblOrder_detail>(db), await RowsAsync<tblMomoPayment>(db),
            await RowsAsync<tblPointHistory>(db), await RowsAsync<tblMembershipCard>(db));

        async Task CheckReturnAsync(HttpClient session, MomoCallbackModel callback, string name,
            HttpStatusCode status = HttpStatusCode.Redirect, string? location = "/Cart/Success",
            bool omitSignature = false)
        {
            var ownerCart = await ReadCartAsync(owner);
            var otherCart = await ReadCartAsync(other);
            var before = await PaymentDataAsync();
            var query = JsonSerializer.SerializeToElement(callback, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                .EnumerateObject().Where(p => !omitSignature || p.Name != "signature")
                .ToDictionary(p => p.Name, p => (string?)p.Value.ToString());
            using var result = await session.GetAsync(QueryHelpers.AddQueryString("/Cart/MomoReturn", query));
            Require(result.StatusCode == status && (location == null || result.Headers.Location?.ToString() == location) &&
                ownerCart == await ReadCartAsync(owner) && otherCart == await ReadCartAsync(other) &&
                before == await PaymentDataAsync(), name);
            Console.WriteLine("MOMO RETURN CART PASS: " + name);
        }

        var a = await EstablishOrderAsync(owner, 1);
        var orderA = await db.tblMomoPayment.AsNoTracking().SingleAsync(p => p.MomoOrderId == a.OrderId);
        await CheckReturnAsync(owner, a, "signed Return before IPN leaves the old cart empty and cannot settle Order A",
            location: "/Cart/Checkout/" + orderA.IdOrder);
        await NotifyAsync(webhook, a);
        Require(await db.tblOrder.AnyAsync(o => o.IdOrder == orderA.IdOrder && o.PaymentTime.HasValue) &&
            await db.tblMomoPayment.AnyAsync(p => p.Id == orderA.Id && p.State == MomoPaymentState.Succeeded && p.TransId == a.TransId),
            "production IPN settles A");
        await CheckReturnAsync(owner, a, "successful Return leaves the cart already consumed by PlaceOrder empty");

        await ChangeCartAsync(owner, "AddToCart", dish.IdMenuItem, 1);
        await ChangeCartAsync(other, "AddToCart", dish.IdMenuItem, 3);
        await CheckReturnAsync(owner, a, "old Return A preserves new Cart B even with the same contents as the original cart");
        await CheckReturnAsync(owner, a, "repeated Return A preserves both carts and all Order/payment data");
        await ChangeCartAsync(owner, "UpdateQuantity", dish.IdMenuItem, 2);
        await CheckReturnAsync(owner, a, "Return A preserves Cart B after quantity changed");
        using (var checkout = await other.GetAsync("/Cart/Checkout/" + orderA.IdOrder))
            Require(checkout.StatusCode == HttpStatusCode.NotFound, "other session does not have access to Order A");
        await CheckReturnAsync(other, a, "valid Return opened by another session cannot clear either session's cart");
        await CheckReturnAsync(owner, a, "Return without a signature preserves the carts and payment data",
            HttpStatusCode.BadRequest, location: null, omitSignature: true);
        var originalSignature = a.Signature;
        a.Signature = new string('0', 64);
        await CheckReturnAsync(owner, a, "Return with an invalid signature preserves the carts and payment data",
            HttpStatusCode.BadRequest, location: null);
        a.Signature = originalSignature;

        foreach (var resultCode in new[] { 1001, 1006 })
        {
            // Start from a real new cart and order for each terminal failure.
            await ChangeCartAsync(other, "RemoveFromCart", dish.IdMenuItem, 0);
            var failed = await EstablishOrderAsync(other, 1);
            failed.ResultCode = resultCode;
            failed.TransId = 0;
            failed.Signature = Fixture.Sign(failed);
            await NotifyAsync(webhook, failed);
            var payment = await db.tblMomoPayment.AsNoTracking().SingleAsync(p => p.MomoOrderId == failed.OrderId);
            Require(payment.State == MomoPaymentState.Failed && payment.ResultCode == resultCode &&
                !await db.tblOrder.AnyAsync(o => o.IdOrder == payment.IdOrder && o.PaymentTime.HasValue),
                "terminal fixture outcome is persisted without paying its Order");
            await ChangeCartAsync(other, "AddToCart", dish.IdMenuItem, 4);
            await CheckReturnAsync(other, failed, $"terminal failure Return ({resultCode}) preserves both carts",
                location: "/Cart/Checkout/" + payment.IdOrder);
        }
    }

    private static HttpClient Client(string url) => new(new HttpClientHandler
    {
        CookieContainer = new CookieContainer(),
        AllowAutoRedirect = false
    }) { BaseAddress = new Uri(url) };

    private static Task<string> ReadCartAsync(HttpClient client) => client.GetStringAsync("/__checks/money-cart");

    private static async Task ChangeCartAsync(HttpClient client, string action, int itemId, int quantity)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = itemId.ToString(CultureInfo.InvariantCulture), ["quantity"] = quantity.ToString(CultureInfo.InvariantCulture)
        });
        using var result = await client.PostAsync("/Cart/" + action, form);
        using var body = JsonDocument.Parse(await result.Content.ReadAsStringAsync());
        Require(result.IsSuccessStatusCode && body.RootElement.GetProperty("success").GetBoolean(), action);
    }

    private static async Task NotifyAsync(HttpClient client, MomoCallbackModel callback)
    {
        using var response = await client.PostAsJsonAsync("/Cart/MomoNotify", callback);
        Require(response.StatusCode == HttpStatusCode.NoContent, "production IPN accepted the signed fixture");
    }

    private static async Task<string> RowsAsync<T>(KDContext db) where T : class => JsonSerializer.Serialize(
        (await db.Set<T>().AsNoTracking().ToListAsync()).Select(e => JsonSerializer.Serialize(db.Entry(e).Properties
            .OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue))).OrderBy(row => row));

    private static void Require(bool success, string description)
    {
        if (!success) throw new InvalidOperationException("MOMO RETURN CART FAIL: " + description);
    }
}
