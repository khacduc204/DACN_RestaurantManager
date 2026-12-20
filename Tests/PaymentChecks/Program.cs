using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Models;
using KD_Restaurant.Extensions;
using KD_Restaurant.ViewModels;
using KD_Restaurant.Areas.Admin.Controllers;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Binders;
using Microsoft.Extensions.Configuration;
using KD_Restaurant.Utilities;

// Offline executable regression checks: no real credentials, ASP.NET startup, SQL Server or network.
Console.WriteLine($"Test runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
if (args.Contains(MembershipSqlHarness.Mode, StringComparer.OrdinalIgnoreCase))
{
    Environment.ExitCode = await MembershipSqlHarness.RunAsync(args);
    return;
}
if (args.Length == 2 && args[0] == "--identity")
{
    try { await SqlServerChecks.RunAsync(args[1], identity: true); }
    catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
    return;
}
if (args.Length == 2 && args[0] == "--consistency")
{
    try { await SqlServerChecks.RunAsync(args[1], consistency: true); }
    catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
    return;
}
if (args.Length == 2 && args[0] == "--orderstate")
{
    try { await SqlServerChecks.RunAsync(args[1], orderState: true); }
    catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
    return;
}
if (args.Length == 2 && args[0] == "--money")
{
    await SqlServerChecks.RunAsync(args[1], money: true);
    return;
}
if (args.Length == 2 && args[0] == "--slider")
{
    await SqlServerChecks.RunAsync(args[1], slider: true);
    return;
}
if (args.Length == 2 && args[0] == "--menu")
{
    await SqlServerChecks.RunAsync(args[1], menu: true);
    return;
}
if (args.Length == 2 && args[0] == "--menuitem")
{
    await SqlServerChecks.RunAsync(args[1], menuItem: true);
    return;
}
if (args.Length == 2 && args[0] == "--checkin")
{
    await SqlServerChecks.RunAsync(args[1], checkIn: true);
    return;
}
if (args.Length == 2 && args[0] == "--seeder")
{
    await SqlServerChecks.RunAsync(args[1], seeder: true);
    return;
}
if (args.Length == 2 && args[0] == "--sqlserver")
{
    await SqlServerChecks.RunAsync(args[1]);
    return;
}
if (args.Length >= 1 && args[0] == "--additional-orders-sql")
{
    try { await AdditionalOrderSqlRunner.RunAsync(args.Skip(1).ToArray()); }
    catch (Exception ex)
    {
        AdditionalOrderSqlTrace.ReportError("runner", ex);
        Environment.ExitCode = 1;
    }
    return;
}
if (args.Contains("--http") || args.Contains("--serve"))
{
    try { await WebChecks.RunAsync(args.Contains("--serve")); }
    catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
    return;
}
try
{
var count = 0;
async Task Check(string name, Func<Task> test)
{
    await test();
    Console.WriteLine($"PASS {++count}: {name}");
}
void Assert(bool condition, string message = "Assertion failed")
{
    if (!condition) throw new Exception(message);
}

await Check("MoMo defaults off and creation is rejected before HTTP; old signatures still verify", async () =>
{
    Assert(!new MomoOptions().NewPaymentsEnabled);
    var disabled = Fixture.Gateway(options: new MomoOptions
    { PartnerCode = "test-partner", AccessKey = "test-access", SecretKey = "test-only-key" });
    Assert(!disabled.NewPaymentsAllowed);
    var result = await disabled.CreatePaymentAsync(new MomoPaymentRequest
    { Amount = 100000, OrderId = "blocked", RequestId = "blocked" });
    Assert(!result.Success && result.PayUrl == null); // NoNetwork throws if HTTP is attempted.
    Assert(disabled.ValidateCallback(Fixture.Callback()));
});
await Check("shared checkout policy rejects every forged MoMo alias and keeps POS/bank/VNPAY", () =>
{
    // Exercise the actual policy used by both SubmitBooking and ConfirmPayment.
    // Never open SQL: this is a guard test, not a persistence/concurrency test.
    using var db = new KDContext(new DbContextOptionsBuilder<KDContext>()
        .UseSqlServer("Server=never-open.invalid;Database=NeverOpen;Integrated Security=True").Options);
    var disabled = Fixture.Gateway(options: new MomoOptions());
    using var services = new ServiceCollection()
        .AddSingleton(Options.Create(new VnpayOptions { Enabled = true, Environment = "Sandbox" }))
        .AddSingleton(Options.Create(new PaymentLedgerOptions { Enabled = true })).BuildServiceProvider();
    var member = new MembershipService(db);
    var controller = new CartController(db, disabled, member, NullLogger<CartController>.Instance,
        new MomoSettlementService(db, disabled, member))
    { ControllerContext = new() { HttpContext = new DefaultHttpContext { RequestServices = services,
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "Customer")], "fixture")) } } };
    var policy = typeof(CartController).GetMethod("CustomerMethodAllowed",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
    bool Allowed(string method, bool items = true) => (bool)policy.Invoke(controller, [method, items])!;
    foreach (var method in new[] { "MOMO", "MOMO_WALLET", "MOMO_ATM", "MOMO_CARD", "momo_wallet" })
        Assert(!Allowed(method) && !Allowed(method, false), method);
    Assert(Allowed("IN_STORE") && Allowed("BANK_TRANSFER") && Allowed("VNPAY"));
    Assert(!Allowed("VNPAY", false));
    return Task.CompletedTask;
});
await Check("disabled MoMo creation does not disable authenticated legacy query", async () =>
{
    var disabled = Fixture.Gateway(new StubNetwork(async request =>
    {
        Assert(request.RequestUri!.AbsolutePath == "/v2/gateway/api/query");
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        return Fixture.QueryResponse(new { partnerCode = "test-partner",
            requestId = body.RootElement.GetProperty("requestId").GetString(), orderId = "payment-1",
            amount = 100000, transId = 123456789, resultCode = 0, responseTime = 1700000000000L, extraData = "" });
    }), new MomoOptions { PartnerCode = "test-partner", AccessKey = "test-access", SecretKey = "test-only-key" });
    Assert(!disabled.NewPaymentsAllowed);
    var result = await disabled.QueryPaymentAsync("payment-1");
    Assert(result?.ResultCode == 0 && result.TransId == 123456789);
});
await Check("Checkout removes MoMo options in both languages without removing supported methods", () =>
{
    var checkout = File.ReadAllText("Views/Cart/Checkout.cshtml");
    Assert(!checkout.Contains("value=\"MOMO") && !checkout.Contains("Booking.MomoUnavailable"));
    foreach (var method in new[] { "IN_STORE", "BANK_TRANSFER", "VNPAY" })
        Assert(checkout.Contains("value=\"" + method + "\""));
    Assert(File.ReadAllText("Program.cs").Contains("PostConfigure<MomoOptions>(options => options.NewPaymentsEnabled = false)"));
    return Task.CompletedTask;
});
if (args.SequenceEqual(new[] { "--discontinue-momo" }))
{
    Console.WriteLine($"Completed {count} MoMo discontinuation checks. Guard/signature/mock HTTP only; no database connections.");
    return;
}

await Check("official callback field order matches independent HMAC vector", () =>
{
    var callback = Fixture.Callback();
    Assert(callback.Signature == "019b1acdf749a16a8122cf2c4bca62e58b82e49958f1a6c0fad27d4470324ea1");
    Assert(Fixture.Gateway().ValidateCallback(callback));
    return Task.CompletedTask;
});

await Check("each missing signed field is rejected; empty extraData remains valid", () =>
{
    var names = new[] { "Signature", "PartnerCode", "OrderId", "RequestId", "Amount", "OrderInfo", "OrderType", "TransId", "ResultCode", "Message", "PayType", "ResponseTime", "ExtraData" };
    foreach (var name in names)
    {
        var callback = Fixture.Callback();
        typeof(MomoCallbackModel).GetProperty(name)!.SetValue(callback, null);
        Assert(!Fixture.Gateway().ValidateCallback(callback), name);
    }
    var missingCode = JsonSerializer.Deserialize<MomoCallbackModel>("{}")!;
    Assert(missingCode.ResultCode == null);
    return Task.CompletedTask;
});

await Check("invalid hex, altered signature, altered fields and invalid numeric values are rejected", () =>
{
    foreach (var signature in new[] { new string('z', 64), new string('0', 64), "abc" })
    {
        var callback = Fixture.Callback(); callback.Signature = signature;
        Assert(!Fixture.Gateway().ValidateCallback(callback));
    }
    foreach (var name in new[] { "Amount", "TransId", "ResponseTime" })
    {
        var callback = Fixture.Callback(); typeof(MomoCallbackModel).GetProperty(name)!.SetValue(callback, 0L);
        callback.Signature = Fixture.Sign(callback);
        Assert(!Fixture.Gateway().ValidateCallback(callback));
    }
    var changed = Fixture.Callback(); changed.Amount++;
    Assert(!Fixture.Gateway().ValidateCallback(changed));
    return Task.CompletedTask;
});

if (args.Length == 1 && args[0] == "--signature-only")
{
    Console.WriteLine($"PASS: {count} existing payment signature test groups; no fixture creation, database, EnsureCreated or network.");
    return;
}
await Check("validly signed but mismatched amount/request/order/partner/extraData/orderInfo cannot settle", async () =>
{
    await using var f = await Fixture.Create();
    foreach (var field in new[] { "Amount", "RequestId", "OrderId", "PartnerCode", "ExtraData", "OrderInfo", "OrderType" })
    {
        var callback = Fixture.Callback();
        var prop = typeof(MomoCallbackModel).GetProperty(field)!;
        prop.SetValue(callback, field == "Amount" ? (object)99999L : "mismatch");
        callback.Signature = Fixture.Sign(callback);
        Assert(!await f.Settlement.ProcessAsync(callback), field);
    }
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == null);
});

await Check("valid IPN settles once; sequential replay preserves timestamp and point history", async () =>
{
    await using var f = await Fixture.Create();
    Assert(await f.Settlement.ProcessAsync(Fixture.Callback()));
    var time = (await f.Db.tblOrder.SingleAsync()).PaymentTime;
    Assert(time != null);
    Assert(await f.Settlement.ProcessAsync(Fixture.Callback()));
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == time);
    Assert(await f.Db.tblPointHistory.CountAsync() == 1);
    Assert((await f.Db.tblMembershipCard.SingleAsync()).Points == 110);
    var otherTransaction = Fixture.Callback(); otherTransaction.TransId++; otherTransaction.Signature = Fixture.Sign(otherTransaction);
    Assert(!await f.Settlement.ProcessAsync(otherTransaction));
});

await Check("Return URL is read-only before and after IPN", async () =>
{
    await using var f = await Fixture.Create();
    await f.Controller().MomoReturn(Fixture.Callback());
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == null);
    Assert(!await f.Db.tblPointHistory.AnyAsync());
    Assert(await f.Settlement.ProcessAsync(Fixture.Callback()));
    var time = (await f.Db.tblOrder.SingleAsync()).PaymentTime;
    await f.Controller().MomoReturn(Fixture.Callback());
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == time);
});

await Check("paid order cannot be reset by changing method or redeem points", async () =>
{
    await using var f = await Fixture.Create();
    Assert(await f.Settlement.ProcessAsync(Fixture.Callback()));
    var time = (await f.Db.tblOrder.SingleAsync()).PaymentTime;
    await f.Controller().ConfirmPayment(1, "BANK_TRANSFER", 0);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == time);
    Assert(await f.Db.tblPointHistory.CountAsync() == 1);
});

await Check("cancelled/completed/inactive orders reject settlement and new payment", async () =>
{
    foreach (var status in new[] { 3, 4 })
    {
        await using var f = await Fixture.Create();
        var booking = await f.Db.tblBooking.SingleAsync(); booking.IdStatus = status;
        await f.Db.SaveChangesAsync();
        Assert(await f.Settlement.ProcessAsync(Fixture.Callback()));
        Assert((await f.Db.tblMomoPayment.SingleAsync()).State == MomoPaymentState.NeedsReview);
        await f.Controller().ConfirmPayment(1, "MOMO", 0);
        Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == null);
    }
});

await Check("restaurant payment remains unpaid without rewinding serving status", async () =>
{
    await using var f = await Fixture.Create(pending: false);
    var booking = await f.Db.tblBooking.SingleAsync(); booking.IdStatus = 2; await f.Db.SaveChangesAsync();
    await f.Controller().ConfirmPayment(1, "BANK_TRANSFER", 0);
    var order = await f.Db.tblOrder.SingleAsync();
    Assert(order.PaymentTime == null && order.Booking.IdStatus == 2);
    Assert(order.PaymentMethod == "Chuyển khoản ngân hàng");
});

await Check("pending online payment blocks conflicting payment method", async () =>
{
    await using var f = await Fixture.Create();
    await f.Controller().ConfirmPayment(1, "BANK_TRANSFER", 0);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentMethod == "Ví MoMo");
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == null);
});

await Check("full points payment remains functional and replay does not redeem twice", async () =>
{
    await using var f = await Fixture.Create(pending: false);
    await f.Controller().ConfirmPayment(1, "MOMO", 100);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime != null);
    Assert((await f.Db.tblMembershipCard.SingleAsync()).Points == 0);
    Assert(await f.Db.tblPointHistory.CountAsync() == 1);
    await f.Controller().ConfirmPayment(1, "MOMO", 100);
    Assert(await f.Db.tblPointHistory.CountAsync() == 1);
});

await Check("insufficient points preserves captured receipt while rolling back order and point writes", async () =>
{
    await using var f = await Fixture.Create();
    var payment = await f.Db.tblMomoPayment.SingleAsync(); payment.Amount = 50000; payment.RedeemPoints = 50; payment.RedeemAmount = 50000;
    var order = await f.Db.tblOrder.SingleAsync(); order.PointsRedeemed = 50; order.RedeemAmount = 50000;
    (await f.Db.tblMembershipCard.SingleAsync()).Points = 10;
    await f.Db.SaveChangesAsync();
    var callback = Fixture.Callback(); callback.Amount = 50000; callback.Signature = Fixture.Sign(callback);
    Assert(await f.Settlement.ProcessAsync(callback));
    f.Db.ChangeTracker.Clear();
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == null);
    Assert((await f.Db.tblMembershipCard.SingleAsync()).Points == 10);
    Assert(!await f.Db.tblPointHistory.AnyAsync());
    var receipt = await f.Db.tblMomoPayment.SingleAsync();
    Assert(receipt.State == MomoPaymentState.NeedsReview && receipt.TransId == callback.TransId);
});

await Check("documented failure is stable and permits restaurant payment retry", async () =>
{
    await using var f = await Fixture.Create();
    var callback = Fixture.Callback(); callback.ResultCode = 1006; callback.Signature = Fixture.Sign(callback);
    Assert(await f.Settlement.ProcessAsync(callback));
    Assert(await f.Settlement.ProcessAsync(callback));
    Assert(!await f.Settlement.ProcessAsync(Fixture.Callback()));
    await f.Controller().ConfirmPayment(1, "BANK_TRANSFER", 0);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == null);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentMethod == "Chuyển khoản ngân hàng");
});

await Check("IPN rejects malformed JSON without touching payment", async () =>
{
    await using var f = await Fixture.Create();
    var controller = f.Controller();
    controller.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("not-json"));
    Assert(await controller.MomoNotify() is BadRequestResult);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == null);
});

await Check("simultaneous callbacks on independent connections settle and earn only once", async () =>
{
    await using var f = await Fixture.Create();
    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task Worker()
    {
        await start.Task;
        for (var retry = 0; retry < 12; retry++)
        {
            await using var db = new KDContext(new DbContextOptionsBuilder<KDContext>()
                .UseSqlite(f.Connection.ConnectionString).Options);
            try
            {
                var settlement = new MomoSettlementService(db, Fixture.Gateway(), new MembershipService(db));
                Assert(await settlement.ProcessAsync(Fixture.Callback()));
                return;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
            {
                // Equivalent to IPN 503 followed by gateway retry after a database lock conflict.
                await Task.Delay(20);
            }
        }
        throw new Exception("Concurrent callback retry budget exhausted");
    }
    var workers = new[] { Task.Run(Worker), Task.Run(Worker) };
    start.SetResult();
    await Task.WhenAll(workers);
    f.Db.ChangeTracker.Clear();
    Assert(await f.Db.tblPointHistory.CountAsync() == 1);
    Assert((await f.Db.tblMembershipCard.SingleAsync()).Points == 110);
    Assert((await f.Db.tblMomoPayment.SingleAsync()).State == MomoPaymentState.Succeeded);
});

await Check("simultaneous direct membership calls retain existing history check safely", async () =>
{
    await using var f = await Fixture.Create();
    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task Worker()
    {
        await start.Task;
        for (var retry = 0; retry < 12; retry++)
        {
            await using var db = new KDContext(new DbContextOptionsBuilder<KDContext>()
                .UseSqlite(f.Connection.ConnectionString).Options);
            try
            {
                var customer = await db.tblCustomer.SingleAsync();
                await new MembershipService(db).AwardPointsAsync(customer, 1, 100000);
                return;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6) { await Task.Delay(20); }
        }
        throw new Exception("Membership concurrency retry budget exhausted");
    }
    var workers = new[] { Task.Run(Worker), Task.Run(Worker) }; start.SetResult();
    await Task.WhenAll(workers);
    Assert(await f.Db.tblPointHistory.CountAsync() == 1);
    Assert((await f.Db.tblMembershipCard.SingleAsync()).Points == 110);
});

await Check("partial points payment uses original rates and atomically records use/earn", async () =>
{
    await using var f = await Fixture.Create();
    var payment = await f.Db.tblMomoPayment.SingleAsync(); payment.Amount = 50000; payment.RedeemPoints = 50; payment.RedeemAmount = 50000;
    var order = await f.Db.tblOrder.SingleAsync(); order.PointsRedeemed = 50; order.RedeemAmount = 50000;
    await f.Db.SaveChangesAsync();
    var callback = Fixture.Callback(); callback.Amount = 50000; callback.Signature = Fixture.Sign(callback);
    Assert(await f.Settlement.ProcessAsync(callback));
    Assert(await f.Settlement.ProcessAsync(callback));
    Assert((await f.Db.tblMembershipCard.SingleAsync()).Points == 55);
    Assert(await f.Db.tblPointHistory.CountAsync() == 2);
});

await Check("changed/already paid orders retain verified receipt for review without a second settlement", async () =>
{
    await using var f = await Fixture.Create();
    var order = await f.Db.tblOrder.SingleAsync(); order.TotalAmount = 110000; await f.Db.SaveChangesAsync();
    Assert(await f.Settlement.ProcessAsync(Fixture.Callback()));
    Assert((await f.Db.tblMomoPayment.SingleAsync()).State == MomoPaymentState.NeedsReview);
    order = await f.Db.tblOrder.SingleAsync(); // Settlement may clear tracking after rollback.
    order.TotalAmount = 100000; order.PaymentTime = DateTime.Now; var time = order.PaymentTime;
    await f.Db.SaveChangesAsync();
    Assert(await f.Settlement.ProcessAsync(Fixture.Callback()));
    Assert(order.PaymentTime == time && !await f.Db.tblPointHistory.AnyAsync());
});

await Check("duplicate gateway transaction ID cannot settle a different request", async () =>
{
    await using var f = await Fixture.Create();
    f.Db.tblMomoPayment.Add(new tblMomoPayment { IdOrder = 1, PartnerCode = "test-partner", RequestId = "older-request",
        MomoOrderId = "older-payment", OrderInfo = "Test order", Amount = 100000, OrderTotal = 100000,
        State = MomoPaymentState.Succeeded, TransId = 123456789 });
    await f.Db.SaveChangesAsync();
    Assert(!await f.Settlement.ProcessAsync(Fixture.Callback()));
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == null);
});

await Check("create request identifiers and amount are committed before HTTP; retry reuses stored URL", async () =>
{
    await using var f = await Fixture.Create(pending: false);
    var calls = 0;
    var gateway = Fixture.Gateway(new StubNetwork(async request =>
    {
        calls++;
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        var body = json.RootElement;
        await using var independent = new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlite(f.Connection.ConnectionString).Options);
        var persisted = await independent.tblMomoPayment.SingleAsync();
        Assert(persisted.RequestId == body.GetProperty("requestId").GetString());
        Assert(persisted.MomoOrderId == body.GetProperty("orderId").GetString());
        Assert(persisted.Amount == long.Parse(body.GetProperty("amount").GetString()!, CultureInfo.InvariantCulture));
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
        {
            partnerCode = "test-partner", requestId = persisted.RequestId, orderId = persisted.MomoOrderId,
            amount = persisted.Amount, resultCode = 0, payUrl = "https://sandbox.invalid/pay"
        })) };
    }));
    Assert(await f.Controller(gateway).ConfirmPayment(1, "MOMO", 0) is RedirectResult);
    f.Db.ChangeTracker.Clear();
    Assert(await f.Controller(gateway).ConfirmPayment(1, "MOMO", 0) is RedirectResult);
    Assert(calls == 1 && await f.Db.tblMomoPayment.CountAsync() == 1);
});

await Check("create response with mismatched identifiers cannot supply a payment URL", async () =>
{
    var gateway = Fixture.Gateway(new StubNetwork(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent("{\"resultCode\":0,\"partnerCode\":\"test-partner\",\"requestId\":\"wrong\",\"orderId\":\"wrong\",\"amount\":100000,\"payUrl\":\"https://sandbox.invalid/pay\"}")
    })));
    var response = await gateway.CreatePaymentAsync(new MomoPaymentRequest
    { RequestId = "request-1", OrderId = "payment-1", Amount = 100000, OrderInfo = "Test order" });
    Assert(!response.Success && response.PayUrl == null);
});

await Check("guest session cannot read, pay or reconcile another session's order", async () =>
{
    await using var f = await Fixture.Create();
    var outsider = f.Controller(ownsOrder: false);
    Assert(await outsider.Checkout(1) is NotFoundResult);
    Assert(await outsider.ConfirmPayment(1, "MOMO", 100) is NotFoundResult);
    Assert(await outsider.ReconcilePayment(1) is NotFoundResult);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == null);
});

await Check("authenticated ownership overrides session grant; inactive owner is denied", async () =>
{
    await using var f = await Fixture.Create(pending: false);
    var other = f.Controller();
    other.HttpContext.User = Fixture.User(2);
    Assert(await other.Checkout(1) is NotFoundResult);
    Assert(await other.ConfirmPayment(1, "BANK_TRANSFER", 0) is NotFoundResult);
    var owner = f.Controller(ownsOrder: false); owner.HttpContext.User = Fixture.User(1);
    Assert(await owner.Checkout(1) is ViewResult);
    (await f.Db.tblUser.SingleAsync(u => u.IdUser == 1)).IsActive = false; await f.Db.SaveChangesAsync();
    Assert(await owner.Checkout(1) is NotFoundResult);
});

await Check("guest cannot overwrite or borrow membership by entering another customer's phone", async () =>
{
    await using var f = await Fixture.Create(pending: false);
    await f.AddMenuDetail();
    var customer = await f.Db.tblCustomer.SingleAsync(c => c.IdCustomer == 1);
    customer.PhoneNumber = "0900000001"; customer.Email = "owner@example.invalid";
    await f.Db.SaveChangesAsync();
    var guest = f.Controller(ownsOrder: false);
    guest.HttpContext.Session.SetObjectAsJson("Cart", new List<CartItem> { new() { IdMenuItem = 1, Price = 100000, OriginalPrice = 100000, Quantity = 1 } });
    await guest.PlaceOrder(1, DateTime.Today.AddDays(1), "Tối 17:00 - 19:00", 2, "Test", "Guest", "0900000001", "guest@example.invalid");
    f.Db.ChangeTracker.Clear();
    customer = await f.Db.tblCustomer.SingleAsync(c => c.IdCustomer == 1);
    Assert(customer.FullName == "Test" && customer.Email == "owner@example.invalid" && customer.IdUser == 1);
    var created = await f.Db.tblOrder.OrderByDescending(o => o.IdOrder).FirstAsync();
    Assert(created.IdCustomer != 1);
    Assert(await OrderAccess.CanAccessAsync(f.Db, guest.User, guest.HttpContext.Session, created.IdOrder));
    Assert(!await f.Db.tblMembershipCard.AnyAsync(c => c.IdCustomer == created.IdCustomer));
});

await Check("account without customer cannot steal an existing phone-linked profile", async () =>
{
    await using var f = await Fixture.Create(pending: false); await f.AddMenuDetail();
    (await f.Db.tblCustomer.SingleAsync()).PhoneNumber = "0900000001"; await f.Db.SaveChangesAsync();
    var controller = f.Controller(ownsOrder: false); controller.HttpContext.User = Fixture.User(2);
    controller.HttpContext.Session.SetObjectAsJson("Cart", new List<CartItem> { new() { IdMenuItem = 1, Price = 100000, OriginalPrice = 100000, Quantity = 1 } });
    await controller.PlaceOrder(1, DateTime.Today.AddDays(1), "Tối 17:00 - 19:00", 2, "Test", "New owner", "0900000001", "new@example.invalid");
    Assert((await f.Db.tblCustomer.SingleAsync(c => c.IdCustomer == 1)).IdUser == 1);
    Assert(await f.Db.tblCustomer.AnyAsync(c => c.IdUser == 2 && c.IdCustomer != 1));
});

await Check("missing configuration cannot create a pending request or block restaurant payment", async () =>
{
    await using var f = await Fixture.Create(pending: false);
    await f.Controller(Fixture.Gateway(options: new MomoOptions())).ConfirmPayment(1, "MOMO", 0);
    Assert(!await f.Db.tblMomoPayment.AnyAsync());
    await f.Controller().ConfirmPayment(1, "BANK_TRANSFER", 0);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentMethod == "Chuyển khoản ngân hàng");
});

await Check("definitively rejected create releases pending without needing an IPN", async () =>
{
    await using var f = await Fixture.Create(pending: false);
    var gateway = Fixture.Gateway(new StubNetwork(async request =>
    {
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()); var body = json.RootElement;
        return Fixture.QueryResponse(new { partnerCode = "test-partner", requestId = body.GetProperty("requestId").GetString(),
            orderId = body.GetProperty("orderId").GetString(), amount = 100000, resultCode = 1006 });
    }));
    await f.Controller(gateway).ConfirmPayment(1, "MOMO", 0);
    Assert((await f.Db.tblMomoPayment.SingleAsync()).State == MomoPaymentState.Failed);
    await f.Controller().ConfirmPayment(1, "BANK_TRANSFER", 0);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentMethod == "Chuyển khoản ngân hàng");
});

await Check("unknown network outcome never releases a pending payment automatically", async () =>
{
    await using var f = await Fixture.Create(pending: false);
    var gateway = Fixture.Gateway(new StubNetwork(_ => throw new HttpRequestException("simulated timeout")));
    await f.Controller(gateway).ConfirmPayment(1, "MOMO", 0);
    Assert((await f.Db.tblMomoPayment.SingleAsync()).State == MomoPaymentState.Pending);
    await f.Controller().ConfirmPayment(1, "BANK_TRANSFER", 0);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentMethod == "Ví MoMo");
});

await Check("official one-step result 9000 settles once and accepts a later success replay", async () =>
{
    await using var f = await Fixture.Create();
    var callback = Fixture.Callback(); callback.ResultCode = 9000; callback.Signature = Fixture.Sign(callback);
    Assert(await f.Settlement.ProcessAsync(callback));
    var time = (await f.Db.tblOrder.SingleAsync()).PaymentTime;
    Assert(await f.Settlement.ProcessAsync(Fixture.Callback()));
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == time && await f.Db.tblPointHistory.CountAsync() == 1);
});

await Check("authenticated query recovers a lost IPN; request uses documented signing fields", async () =>
{
    await using var f = await Fixture.Create();
    var gateway = Fixture.Gateway(new StubNetwork(async request =>
    {
        Assert(request.RequestUri!.AbsolutePath == "/v2/gateway/api/query");
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()); var body = json.RootElement;
        var queryId = body.GetProperty("requestId").GetString();
        var raw = $"accessKey=test-access&orderId=payment-1&partnerCode=test-partner&requestId={queryId}";
        var expected = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("test-only-key"), Encoding.UTF8.GetBytes(raw)));
        Assert(expected.Equals(body.GetProperty("signature").GetString(), StringComparison.OrdinalIgnoreCase));
        return Fixture.QueryResponse(new { partnerCode = "test-partner", requestId = queryId, orderId = "payment-1",
            amount = 100000, transId = 123456789, resultCode = 0, responseTime = 1700000000000L, extraData = "" });
    }));
    await f.Controller(gateway).ReconcilePayment(1);
    Assert((await f.Db.tblMomoPayment.SingleAsync()).State == MomoPaymentState.Succeeded);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime != null);
    Assert(await f.Db.tblPointHistory.CountAsync() == 1);
});

await Check("query mismatch or incomplete response cannot release or confirm payment", async () =>
{
    await using var f = await Fixture.Create();
    var gateway = Fixture.Gateway(new StubNetwork(async request =>
    {
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        return Fixture.QueryResponse(new { partnerCode = "test-partner", requestId = json.RootElement.GetProperty("requestId").GetString(),
            orderId = "payment-1", amount = 99999, transId = 123456789, resultCode = 0, responseTime = 1700000000000L, extraData = "" });
    }));
    await f.Controller(gateway).ReconcilePayment(1);
    Assert((await f.Db.tblMomoPayment.SingleAsync()).State == MomoPaymentState.Pending);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == null);
});

await Check("query of final expired request safely permits a different payment method", async () =>
{
    await using var f = await Fixture.Create();
    var gateway = Fixture.Gateway(new StubNetwork(async request =>
    {
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        return Fixture.QueryResponse(new { partnerCode = "test-partner", requestId = json.RootElement.GetProperty("requestId").GetString(),
            orderId = "payment-1", amount = 100000, transId = 0, resultCode = 1005, responseTime = 1700000000000L, extraData = "" });
    }));
    await f.Controller(gateway).ReconcilePayment(1);
    Assert((await f.Db.tblMomoPayment.SingleAsync()).State == MomoPaymentState.Failed);
    await f.Controller().ConfirmPayment(1, "BANK_TRANSFER", 0);
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentMethod == "Chuyển khoản ngân hàng");
});

await Check("captured receipt survives insufficient points and can be applied once after review", async () =>
{
    await using var f = await Fixture.Create();
    var payment = await f.Db.tblMomoPayment.SingleAsync(); payment.Amount = 50000; payment.RedeemPoints = 50; payment.RedeemAmount = 50000;
    var order = await f.Db.tblOrder.SingleAsync(); order.PointsRedeemed = 50; order.RedeemAmount = 50000;
    (await f.Db.tblMembershipCard.SingleAsync()).Points = 10; await f.Db.SaveChangesAsync();
    var callback = Fixture.Callback(); callback.Amount = 50000; callback.Signature = Fixture.Sign(callback);
    Assert(await f.Settlement.ProcessAsync(callback));
    payment = await f.Db.tblMomoPayment.SingleAsync(); var receiptTime = payment.CompletedAt;
    Assert(payment.State == MomoPaymentState.NeedsReview && payment.TransId == 123456789);
    await f.AllowCashierAsync();
    Assert(!JsonSuccess(await f.Admin().CompleteOrder(new() { BookingId = 1, AmountGiven = 100000, PaymentMethod = "Tiền mặt" })));
    (await f.Db.tblMembershipCard.SingleAsync()).Points = 100; await f.Db.SaveChangesAsync();
    Assert(await f.Settlement.ReconcileAsync(payment.Id));
    Assert(await f.Settlement.ReconcileAsync(payment.Id));
    Assert((await f.Db.tblMomoPayment.SingleAsync()).CompletedAt == receiptTime);
    Assert((await f.Db.tblMembershipCard.SingleAsync()).Points == 55 && await f.Db.tblPointHistory.CountAsync() == 2);
});

await Check("cashier cannot collect again while an online request is unresolved", async () =>
{
    await using var f = await Fixture.Create();
    await f.AllowCashierAsync();
    Assert(!JsonSuccess(await f.Admin().CompleteOrder(new() { BookingId = 1, AmountGiven = 100000, PaymentMethod = "Tiền mặt" })));
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == null);
});

await Check("cashier replays prepaid settlement without ending service or awarding points twice", async () =>
{
    await using var f = await Fixture.Create(); await f.AddMenuDetail();
    await f.AllowCashierAsync();
    Assert(await f.Settlement.ProcessAsync(Fixture.Callback()));
    var order = await f.Db.tblOrder.SingleAsync(); var time = order.PaymentTime;
    var admin = f.Admin(); var request = new BookingPaymentRequest { BookingId = 1, AmountGiven = 0, PaymentMethod = "Tiền mặt" };
    Assert(JsonSuccess(await admin.CompleteOrder(request)));
    Assert(JsonSuccess(await admin.CompleteOrder(request)));
    Assert(order.PaymentTime == time && order.PaymentMethod == "Ví MoMo");
    Assert(order.Booking.IdStatus == 1 && order.Booking.ServiceEndedAtUtc == null &&
        order.TimeOut == null && await f.Db.tblPointHistory.CountAsync() == 1);
});

await Check("cashier cash settlement records payment and membership exactly once", async () =>
{
    await using var f = await Fixture.Create(pending: false); await f.AddMenuDetail();
    await f.AllowCashierAsync();
    var admin = f.Admin(); var request = new BookingPaymentRequest { BookingId = 1, AmountGiven = 100000, PaymentMethod = "Tiền mặt" };
    Assert(JsonSuccess(await admin.CompleteOrder(request)));
    var time = (await f.Db.tblOrder.SingleAsync()).PaymentTime;
    Assert(JsonSuccess(await admin.CompleteOrder(request)));
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentTime == time && time != null);
    Assert((await f.Db.tblMembershipCard.SingleAsync()).Points == 110 && await f.Db.tblPointHistory.CountAsync() == 1);
});

await Check("cashier refuses changed prepaid menu instead of charging the whole order again", async () =>
{
    await using var f = await Fixture.Create(); await f.AddMenuDetail();
    await f.AllowCashierAsync();
    Assert(await f.Settlement.ProcessAsync(Fixture.Callback()));
    (await f.Db.tblOrder_detail.SingleAsync()).Amount = 120000; await f.Db.SaveChangesAsync();
    Assert(!JsonSuccess(await f.Admin().CompleteOrder(new() { BookingId = 1, AmountGiven = 120000, PaymentMethod = "Tiền mặt" })));
    Assert((await f.Db.tblOrder.SingleAsync()).PaymentMethod == "Ví MoMo");
});

await Check("MVC query binding preserves signed empty strings instead of converting them to null", async () =>
{
    using var services = new ServiceCollection().AddLogging().AddControllers().Services.BuildServiceProvider();
    var metadataProvider = services.GetRequiredService<IModelMetadataProvider>();
    foreach (var name in new[] { "ExtraData", "Message" })
    {
        var http = new DefaultHttpContext(); http.Request.QueryString = new QueryString($"?{name}=");
        var values = new QueryStringValueProvider(BindingSource.Query, http.Request.Query, CultureInfo.InvariantCulture);
        var metadata = metadataProvider.GetMetadataForProperty(typeof(MomoCallbackModel), name);
        var action = new ActionContext(http, new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var binding = DefaultModelBindingContext.CreateBindingContext(action, values, metadata, null, name);
        await new SimpleTypeModelBinder(typeof(string), NullLoggerFactory.Instance).BindModelAsync(binding);
        Assert(binding.Result.IsModelSet && binding.Result.Model is string value && value == "", name);
    }
});

await Check("invalid or unconfigured gateway refuses query without sending HTTP", async () =>
{
    var gateway = Fixture.Gateway(options: new MomoOptions());
    Assert(await gateway.QueryPaymentAsync("payment-1") == null);
    Assert(gateway.ConfigurationError() != null);
});

await Check("original-price migration matches SQL Server mapping and only adds a nullable snapshot", OrderSnapshotChecks.MappingAsync);
await Check("PlaceOrder late detail-save failure rolls back its complete graph and preserves the cart", OrderSnapshotChecks.RollbackAsync);
await Check("BO-02.4 Booking lifecycle and service clock guards", BookingOrderGuardChecks.BookingLifecycleAsync);
await Check("BO-02.4 Order and payment state guards", BookingOrderGuardChecks.OrderReadinessAsync);
await Check("BO-02.4 all Orders and booking payment obligations gate finish and additional Order", BookingOrderGuardChecks.ObligationsAsync);
await Check("BO-02.4 MoMo settlement preserves legacy service clock and Serving Booking", BookingOrderGuardChecks.SettlementDoesNotCloseAsync);
await Check("BO-02.4 shared branch checks keep existing operation-specific grants", BookingOrderGuardChecks.BranchAccessAsync);
await Check("membership: concurrent orders use the balance after the first commit", MembershipLockChecks.CommitThenReadAsync);
await Check("membership: concurrent order can redeem after the first rolls back", MembershipLockChecks.RollbackThenReadAsync);
await Check("membership: late failure rolls back points and retry settles exactly once", MembershipLockChecks.RetryAsync);
await Check("membership: preview ignores a stale tracked balance", MembershipLockChecks.StaleCardAsync);
await Check("membership: confirmation without redemption leaves card and history unchanged", MembershipLockChecks.NoRedemptionAsync);
await Check("settlement membership: cash Earn and replay preserve a single history entry", MembershipLockChecks.CashReplayAsync);
await Check("settlement membership: two Bookings sharing one card each earn once", MembershipLockChecks.CashWithCashAsync);
await Check("settlement membership: cash Earn and full points confirmation share a card", MembershipLockChecks.CashWithConfirmAsync);
await Check("settlement membership: cash Earn and MoMo receipt application share a card", MembershipLockChecks.CashWithMomoAsync);
await Check("settlement membership: pre-commit failure rolls back Earn and retry is idempotent", MembershipLockChecks.CashRollbackAsync);
await Check("settlement membership: missing card, guest, and mismatched customer", MembershipLockChecks.CashWithoutMembershipAsync);

bool JsonSuccess(IActionResult result) => result is JsonResult json &&
    JsonSerializer.SerializeToElement(json.Value).GetProperty("success").GetBoolean();

Console.WriteLine($"Completed {count} offline checks.");
}
catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }

sealed class Fixture : IAsyncDisposable
{
    public required KDContext Db { get; init; }
    public required SqliteConnection Connection { get; init; }
    public required MomoSettlementService Settlement { get; init; }
    public static MomoPaymentService Gateway(HttpMessageHandler? handler = null, MomoOptions? options = null) => new(new HttpClient(handler ?? new NoNetwork()),
        Options.Create(options ?? new MomoOptions { NewPaymentsEnabled = true, PartnerCode = "test-partner", AccessKey = "test-access", SecretKey = "test-only-key" }),
        NullLogger<MomoPaymentService>.Instance);

    public static MomoCallbackModel Callback()
    {
        var c = new MomoCallbackModel { PartnerCode = "test-partner", OrderId = "payment-1", RequestId = "request-1", Amount = 100000,
            ExtraData = "", Message = "Successful.", OrderInfo = "Test order", OrderType = "momo_wallet", PayType = "qr",
            ResponseTime = 1700000000000, ResultCode = 0, TransId = 123456789 };
        c.Signature = Sign(c); return c;
    }

    // Independent test-side signing code, never uses production configuration.
    public static string Sign(MomoCallbackModel c)
    {
        var raw = FormattableString.Invariant($"accessKey=test-access&amount={c.Amount}&extraData={c.ExtraData}&message={c.Message}&orderId={c.OrderId}&orderInfo={c.OrderInfo}&orderType={c.OrderType}&partnerCode={c.PartnerCode}&payType={c.PayType}&requestId={c.RequestId}&responseTime={c.ResponseTime}&resultCode={c.ResultCode}&transId={c.TransId}");
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("test-only-key"), Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }

    public static async Task<Fixture> Create(bool pending = true)
    {
        var connection = new SqliteConnection($"Data Source=payment-checks-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=1");
        await connection.OpenAsync();
        var db = new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.tblRole.Add(new tblRole { IdRole = 1, RoleName = "Customer" });
        db.tblUser.AddRange(new tblUser { IdUser = 1, IdRole = 1, UserName = "test-owner", Password = "test-only", IsActive = true },
            new tblUser { IdUser = 2, IdRole = 1, UserName = "test-other", Password = "test-only", IsActive = true });
        db.tblBranch.Add(new tblBranch { IdBranch = 1, IsActive = true });
        db.tblCustomer.Add(new tblCustomer { IdCustomer = 1, IdUser = 1, FullName = "Test", IsActive = true });
        db.tblBooking_status.AddRange(new tblBooking_status { IdStatus = 1 }, new tblBooking_status { IdStatus = 2 },
            new tblBooking_status { IdStatus = 3 }, new tblBooking_status { IdStatus = 4 });
        db.tblBooking.Add(new tblBooking { IdBooking = 1, IdCustomer = 1, IdBranch = 1, isActive = true, IdStatus = 1, BookingDate = DateTime.Today });
        db.tblOrder.Add(new tblOrder { IdOrder = 1, IdBooking = 1, IdCustomer = 1, OriginalAmount = 100000, TotalAmount = 100000, OrderDate = DateTime.Now, PaymentMethod = "Ví MoMo" });
        db.tblMembershipCard.Add(new tblMembershipCard { IdCard = 1, IdCustomer = 1, CardNumber = "TEST", Points = 100 });
        if (pending) db.tblMomoPayment.Add(new tblMomoPayment { IdOrder = 1, PartnerCode = "test-partner", MomoOrderId = "payment-1",
            RequestId = "request-1", OrderInfo = "Test order", Amount = 100000, OrderTotal = 100000, PaymentMethod = "Ví MoMo" });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var membership = new MembershipService(db);
        var fixture = new Fixture { Db = db, Connection = connection, Settlement = new MomoSettlementService(db, Gateway(), membership) };
        await fixture.AddMenuDetail(); // Valid new-order fixture: a header alone no longer represents a payable order.
        db.ChangeTracker.Clear();
        return fixture;
    }

    public CartController Controller(IMomoPaymentService? gateway = null, bool ownsOrder = true)
    {
        var http = new DefaultHttpContext(); http.Session = new MemorySession();
        if (ownsOrder) OrderAccess.GrantCreatedOrder(http.Session, 1);
        return new CartController(Db, gateway ?? Gateway(), new MembershipService(Db), NullLogger<CartController>.Instance,
            gateway == null ? Settlement : new MomoSettlementService(Db, gateway, new MembershipService(Db)))
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            Url = new TestUrlHelper(),
            TempData = new TempDataDictionary(http, new MemoryTempData())
        };
    }

    public static ClaimsPrincipal User(int id) => new(new ClaimsIdentity(new[]
        { new Claim(ClaimTypes.NameIdentifier, id.ToString(CultureInfo.InvariantCulture)) }, "test"));

    public static HttpResponseMessage QueryResponse(object body) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(body)) };

    public async Task AddMenuDetail()
    {
        if (await Db.tblOrder_detail.AnyAsync(d => d.IdOrder == 1)) return;
        Db.tblMenuCategory.Add(new tblMenuCategory { IdCategory = 1, Title = "Test" });
        Db.tblMenuItem.Add(new tblMenuItem { IdMenuItem = 1, IdCategory = 1, Title = "Test dish", Price = 100000,
            CreatedDate = DateTime.Now, ModifiedDate = DateTime.Now });
        Db.tblOrder_detail.Add(new tblOrder_detail { IdOrder = 1, IdMenuItem = 1, Quantity = 1, OriginalPrice = 100000, PriceSale = 100000, Amount = 100000 });
        await Db.SaveChangesAsync();
    }

    public async Task AllowCashierAsync()
    {
        Db.Add(new tblRole { IdRole = 2, RoleName = RoleNames.Admin });
        Db.Add(new tblUser { IdUser = 3, IdRole = 2, UserName = "fixture-cashier", IsActive = true });
        Db.Add(new tblRolePermission { IdRole = 2, PermissionKey = PermissionKeys.BookingManagement, IsAllowed = true });
        (await Db.tblBooking.SingleAsync()).IdBranch = 1;
        await Db.SaveChangesAsync();
    }

    public static DefaultHttpContext CashierContext(int userId) => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString(CultureInfo.InvariantCulture)),
            new Claim(ClaimTypes.Role, RoleNames.Admin)], "fixture")),
        RequestServices = CashierServices
    };

    private static readonly IServiceProvider CashierServices = new ServiceCollection().AddSingleton<IConfiguration>(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OrderSettlement:AllowedBranchesByUser:1:0"] = "1",
            ["OrderSettlement:AllowedBranchesByUser:3:0"] = "1",
            ["OrderVoid:AllowedBranchesByUser:3:0"] = "1",
            ["BookingOrderCreation:AllowedBranchesByUser:1:0"] = "1",
            ["BookingOrderCreation:AllowedBranchesByUser:3:0"] = "1"
        }).Build()).BuildServiceProvider();

    public BookingsController Admin() => new(Db, NullLogger<BookingsController>.Instance, new NoNotifications(), Settlement)
    {
        ControllerContext = new ControllerContext { HttpContext = CashierContext(3) },
        Url = new TestUrlHelper()
    };

    public async ValueTask DisposeAsync() { await Db.DisposeAsync(); await Connection.DisposeAsync(); }
}

sealed class NoNetwork : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        throw new Exception("Network calls are forbidden in offline checks.");
}
sealed class NoNotifications : IBookingNotificationService
{
    public Task SendTableAssignmentEmailAsync(tblBooking booking, tblTable table, CancellationToken token = default) => Task.CompletedTask;
    public Task SendBookingCancelledEmailAsync(tblBooking booking, string? reason, CancellationToken token = default) => Task.CompletedTask;
}
sealed class StubNetwork(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request);
}
sealed class TestUrlHelper : IUrlHelper
{
    public ActionContext ActionContext { get; } = new();
    public string? Action(UrlActionContext context) => $"https://sandbox.invalid/Cart/{context.Action}";
    public string? Content(string? path) => path;
    public bool IsLocalUrl(string? url) => false;
    public string? Link(string? routeName, object? values) => null;
    public string? RouteUrl(UrlRouteContext context) => null;
}
sealed class MemoryTempData : ITempDataProvider
{
    public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
    public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
}
sealed class MemorySession : ISession
{
    readonly Dictionary<string, byte[]> values = new();
    public bool IsAvailable => true;
    public string Id => "test-session";
    public IEnumerable<string> Keys => values.Keys;
    public void Clear() => values.Clear();
    public Task CommitAsync(CancellationToken token = default) => Task.CompletedTask;
    public Task LoadAsync(CancellationToken token = default) => Task.CompletedTask;
    public void Remove(string key) => values.Remove(key);
    public void Set(string key, byte[] value) => values[key] = value;
    public bool TryGetValue(string key, out byte[] value) => values.TryGetValue(key, out value!);
}
