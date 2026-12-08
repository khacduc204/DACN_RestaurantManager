using System.Data.Common;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Migrations;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

internal static class MoneyConsistencyChecks
{
    private static int httpCount, sqlCount;
    private static void Assert(bool ok, string name, bool sql = false)
    {
        if (!ok) throw new Exception("BO03 FAILED: " + name);
        Console.WriteLine($"BO03 {(sql ? "SQL" : "HTTP")} PASS {(sql ? ++sqlCount : ++httpCount)}: {name}");
    }
    private static async Task<string> Rows<T>(KDContext db) where T : class => JsonSerializer.Serialize(
        (await db.Set<T>().AsNoTracking().ToListAsync()).Select(e => JsonSerializer.Serialize(db.Entry(e).Properties
            .OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue))).OrderBy(s => s));
    private static async Task<string> Snapshot(KDContext db) => string.Join("|", await Rows<tblCustomer>(db), await Rows<tblBooking>(db),
        await Rows<tblOrder>(db), await Rows<tblOrder_detail>(db), await Rows<tblMomoPayment>(db), await Rows<tblMembershipCard>(db), await Rows<tblPointHistory>(db));
    private static async Task<(tblOrder Order, tblOrder_detail Detail)> Order(KDContext db, int menuId, int? customer = null)
    {
        var booking = new tblBooking { IdBranch = 1, IdCustomer = customer, isActive = true, IdStatus = 1, BookingDate = DateTime.Today };
        var order = new tblOrder { Booking = booking, IdCustomer = customer, OriginalAmount = 100000, TotalAmount = 100000, OrderDate = DateTime.Now };
        var detail = new tblOrder_detail { Order = order, IdMenuItem = menuId, Quantity = 1, OriginalPrice = 100000, PriceSale = 100000, Amount = 100000 };
        db.Add(detail); await db.SaveChangesAsync(); return (order, detail);
    }
    private static tblMomoPayment Payment(tblOrder order) => new() { Order = order, PartnerCode = "test-partner", RequestId = Guid.NewGuid().ToString("N"),
        MomoOrderId = Guid.NewGuid().ToString("N"), OrderInfo = "Test order", Amount = order.PayableAmount, OrderTotal = order.TotalAmount!.Value,
        RedeemPoints = order.PointsRedeemed.GetValueOrDefault(), RedeemAmount = order.RedeemAmount.GetValueOrDefault(), PaymentMethod = "Ví MoMo" };
    private static BookingsController Admin(KDContext db) => new(db, NullLogger<BookingsController>.Instance, new NoNotifications(),
        new MomoSettlementService(db, Fixture.Gateway(), new MembershipService(db)))
        { ControllerContext = new ControllerContext { HttpContext = Fixture.CashierContext(1) }, Url = new TestUrlHelper() };

    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        var db = fixture.Db; db.ChangeTracker.Clear();
        var item = new tblMenuItem { IdCategory = 1, Title = "BO03 snapshot", Price = 100000, PriceSale = 80000, IsActive = true,
            CreatedDate = DateTime.Now, ModifiedDate = DateTime.Now };
        db.Add(item); await db.SaveChangesAsync();
        HttpClient Client() => new(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = new Uri(url) };
        using var guest = Client(); using var user = Client(); using var admin = Client();
        await user.GetAsync("/__checks/login/1"); await admin.GetAsync("/__checks/login/3");
        async Task<HttpResponseMessage> Post(HttpClient client, string path, Dictionary<string, string> fields)
        {
            var tokenPath = ReferenceEquals(client, admin) ? "/Admin/Menu" : ReferenceEquals(client, user) ? "/Cart/Checkout/1" : "/Account/Login";
            var html = await client.GetStringAsync(tokenPath);
            fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            return await client.PostAsync(path, new FormUrlEncodedContent(fields));
        }
        async Task<bool> JsonOk(HttpResponseMessage response) => response.IsSuccessStatusCode &&
            JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("success").GetBoolean();
        using (var add = await guest.PostAsync("/Cart/AddToCart", new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = item.IdMenuItem.ToString(), ["quantity"] = "1" })))
            Assert(await JsonOk(add), "Cart captures new original/sale prices");
        item.Price = 123000; item.PriceSale = 90000; await db.SaveChangesAsync();
        using (var place = await Post(guest, "/Cart/PlaceOrder", new() { ["IdBranch"] = "1", ["BookingDate"] = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"),
            ["TimeSlot"] = "17:00", ["NumberGuests"] = "2", ["FullName"] = "BO03 guest", ["PhoneNumber"] = "0900000001", ["Email"] = "bo03@example.invalid" }))
            Assert(place.StatusCode == HttpStatusCode.Redirect, "PlaceOrder uses preexisting Cart snapshots, no catalog repricing");
        var created = await db.tblOrder.AsNoTracking().OrderByDescending(o => o.IdOrder).FirstAsync();
        var first = await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.IdOrder == created.IdOrder);
        Assert(created.TotalAmount == 80000 && created.OriginalAmount == 100000 && first.PriceSale == 80000 && first.OriginalPrice == 100000,
            "100000 original / 80000 sale: both detail snapshots and G/H exact");
        using (var add = await Post(admin, "/Admin/Bookings/AddMenuItem", new() { ["BookingId"] = created.IdBooking.ToString()!, ["MenuItemId"] = item.IdMenuItem.ToString(), ["Quantity"] = "1" }))
            Assert(await JsonOk(add), "Admin adds new line using current catalog snapshot");
        var second = await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.IdOrder == created.IdOrder && d.Id != first.Id);
        Assert(second.OriginalPrice == 123000 && second.PriceSale == 90000 && (await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == created.IdOrder)).OriginalAmount == 223000,
            "new line captures new prices without modifying old line");
        item.Price = 200000; item.PriceSale = 150000; await db.SaveChangesAsync();
        using (var update = await Post(admin, "/Admin/Bookings/UpdateOrderItem", new() { ["DetailId"] = first.Id.ToString(), ["Quantity"] = "2" }))
            Assert(await JsonOk(update), "Admin quantity update succeeds from stored snapshots");
        var header = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == created.IdOrder);
        Assert(header.TotalAmount == 250000 && header.OriginalAmount == 323000 && (await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.Id == first.Id)).Amount == 160000,
            "quantity update synchronizes D=H and G atomically");
        using (var remove = await Post(admin, "/Admin/Bookings/UpdateOrderItem", new() { ["DetailId"] = second.Id.ToString(), ["Quantity"] = "1", ["Remove"] = "true" }))
            Assert(await JsonOk(remove), "Remove is explicit and succeeds");
        header = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == created.IdOrder);
        Assert(header.TotalAmount == 160000 && header.OriginalAmount == 200000, "Remove synchronizes only selected Order headers");

        foreach (var corruption in new[] { "header", "gross", "amount", "zero", "negative", "missing-original", "missing-sale", "redemption-rate", "redemption-excess", "earned-negative", "overflow" })
        {
            var f = await Order(db, item.IdMenuItem, 1);
            switch (corruption)
            {
                case "header": f.Order.TotalAmount = 90000; break;
                case "gross": f.Order.OriginalAmount = 90000; break;
                case "amount": f.Detail.Amount = 110000; break;
                case "zero": f.Detail.Quantity = 0; break;
                case "negative": f.Detail.Quantity = -1; break;
                case "missing-original": f.Detail.OriginalPrice = null; break;
                case "missing-sale": f.Detail.PriceSale = null; break;
                case "redemption-rate": f.Order.PointsRedeemed = 10; f.Order.RedeemAmount = 9000; break;
                case "redemption-excess": f.Order.PointsRedeemed = 101; f.Order.RedeemAmount = 101000; break;
                case "earned-negative": f.Order.PointsEarned = -1; break;
                case "overflow": f.Detail.Quantity = int.MaxValue; break;
            }
            await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var before = await Snapshot(db);
            using (var cash = await Post(admin, "/Admin/Bookings/CompleteOrder", new() { ["BookingId"] = f.Order.IdBooking.ToString()!, ["AmountGiven"] = "500000", ["PaymentMethod"] = "Tiền mặt" }))
                Assert(!await JsonOk(cash) && before == await Snapshot(db), corruption + ": cash rejects without header repair or point writes");
            using (var confirm = await Post(user, "/Cart/ConfirmPayment", new() { ["id"] = f.Order.IdOrder.ToString(), ["paymentMethod"] = "MOMO", ["redeemPoints"] = "0" }))
                Assert(confirm.StatusCode == HttpStatusCode.Redirect && confirm.Headers.Location!.ToString().Contains("Checkout") && before == await Snapshot(db),
                    corruption + ": Confirm rejects before creating any gateway request");
            if (corruption is "missing-original" or "missing-sale")
            {
                var html = await admin.GetStringAsync("/Admin/Bookings/Invoice?bookingId=" + f.Order.IdBooking);
                Assert(WebUtility.HtmlDecode(html).Contains("Chưa xác định") && before == await Snapshot(db), "legacy unknown snapshot displays unknown without catalog backfill");
            }
        }
        foreach (var mismatch in new[] { "amount", "redeem", "points" })
        {
            var f = await Order(db, item.IdMenuItem, 1); var pending = Payment(f.Order); pending.PayUrl = "https://sandbox.invalid/pending";
            if (mismatch == "amount") pending.Amount = 90000;
            if (mismatch == "redeem") pending.RedeemAmount = 10000;
            if (mismatch == "points") { pending.RedeemPoints = 10; pending.RedeemAmount = 10000; pending.Amount = 90000; }
            db.Add(pending); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var before = await Snapshot(db);
            using var retry = await Post(user, "/Cart/ConfirmPayment", new() { ["id"] = f.Order.IdOrder.ToString(), ["paymentMethod"] = "MOMO", ["redeemPoints"] = pending.RedeemPoints.ToString() });
            Assert(retry.StatusCode == HttpStatusCode.Redirect && retry.Headers.Location!.ToString().Contains("Checkout") && before == await Snapshot(db),
                "pending request " + mismatch + " mismatch refuses stored PayUrl reuse without changing request/header");
        }
        foreach (var badState in new[] { MomoPaymentState.Succeeded, (MomoPaymentState)99 })
        {
            var f = await Order(db, item.IdMenuItem, 1); var unexpected = Payment(f.Order); unexpected.State = badState;
            if (badState == MomoPaymentState.Succeeded) unexpected.TransId = 4200000000L;
            db.Add(unexpected); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var before = await Snapshot(db);
            using (var cash = await Post(admin, "/Admin/Bookings/CompleteOrder", new() { ["BookingId"] = f.Order.IdBooking.ToString()!, ["AmountGiven"] = "100000", ["PaymentMethod"] = "Tiền mặt" }))
                Assert(!await JsonOk(cash) && before == await Snapshot(db), badState + " ledger with unpaid Order cannot collect cash again");
            using (var confirm = await Post(user, "/Cart/ConfirmPayment", new() { ["id"] = f.Order.IdOrder.ToString(), ["paymentMethod"] = "BANK_TRANSFER" }))
                Assert(confirm.StatusCode == HttpStatusCode.Redirect && before == await Snapshot(db), badState + " ledger blocks another payment request");
            if (badState == MomoPaymentState.Succeeded)
                Assert(!await fixture.Settlement.ReconcileAsync(unexpected.Id) && before == await Snapshot(db), "Succeeded receipt without paid Order is not falsely reconciled or auto-repaired");
        }
        foreach (var mismatch in new[] { "header", "detail", "missing-original" })
        {
            var f = await Order(db, item.IdMenuItem, 1); var payment = Payment(f.Order); db.Add(payment); await db.SaveChangesAsync();
            if (mismatch == "header") f.Order.TotalAmount = 90000;
            else if (mismatch == "detail") { f.Detail.Quantity = 2; f.Detail.Amount = 200000; }
            else f.Detail.OriginalPrice = null;
            await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            var pointBefore = await Rows<tblPointHistory>(db); var cardBefore = await Rows<tblMembershipCard>(db);
            var callback = Fixture.Callback(); callback.OrderId = payment.MomoOrderId; callback.RequestId = payment.RequestId;
            callback.TransId = 4300000000L + payment.Id; callback.Signature = Fixture.Sign(callback);
            using (var ipn = await user.PostAsync("/Cart/MomoNotify", new StringContent(JsonSerializer.Serialize(callback), System.Text.Encoding.UTF8, "application/json")))
                Assert(ipn.StatusCode == HttpStatusCode.NoContent, "verified IPN retains receipt despite " + mismatch + " mismatch");
            var received = await db.tblMomoPayment.AsNoTracking().SingleAsync(p => p.Id == payment.Id);
            Assert(received.State == MomoPaymentState.NeedsReview && received.Amount == 100000 && received.OrderTotal == 100000 && received.TransId == callback.TransId &&
                !(await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == f.Order.IdOrder)).PaymentTime.HasValue &&
                pointBefore == await Rows<tblPointHistory>(db) && cardBefore == await Rows<tblMembershipCard>(db), "receipt immutable; apply rollback preserves order/card/history");
            var before = await Snapshot(db);
            using (var repeat = await Post(user, "/Cart/ConfirmPayment", new() { ["id"] = f.Order.IdOrder.ToString(), ["paymentMethod"] = "BANK_TRANSFER" }))
                Assert(repeat.StatusCode == HttpStatusCode.Redirect && before == await Snapshot(db), "NeedsReview cannot start another collection");
            var display = await OrderMoneyDisplay.BuildAsync(db, fixture.Settlement, await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == f.Order.IdOrder));
            Assert(display.RecordedAmount == 0 && display.ReceiptAwaitingApplication == 100000 && display.HasOutstanding, "unapplied receipt shown separately from settled money");
            if (mismatch == "header")
            {
                var repair = await db.tblOrder.SingleAsync(o => o.IdOrder == f.Order.IdOrder); repair.TotalAmount = 100000; await db.SaveChangesAsync(); // explicit test-only repair, not production behavior
                Assert(await fixture.Settlement.ReconcileAsync(payment.Id) && await fixture.Settlement.ReconcileAsync(payment.Id), "reconciliation after explicit fixture repair applies exactly once");
                Assert(await db.tblPointHistory.CountAsync(h => h.ReferenceId == f.Order.IdOrder && h.ChangeType == "Earn") == 1 &&
                    (await db.tblMomoPayment.AsNoTracking().SingleAsync(p => p.Id == payment.Id)).CompletedAt == received.CompletedAt, "reconcile preserves receipt time and single Earn");
            }
        }
        var partial = await Order(db, item.IdMenuItem, 1); partial.Order.PointsRedeemed = 10; partial.Order.RedeemAmount = 10000;
        var partialPayment = Payment(partial.Order); db.Add(partialPayment); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var preview = await OrderMoneyDisplay.BuildAsync(db, fixture.Settlement, await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == partial.Order.IdOrder));
        Assert(preview.RedeemedAmount == 0 && preview.PreviewRedeemAmount == 10000 && preview.RecordedAmount == 0, "points preview is not displayed as already used");
        var valid = Fixture.Callback(); valid.OrderId = partialPayment.MomoOrderId; valid.RequestId = partialPayment.RequestId; valid.Amount = 90000;
        valid.TransId = 4400000000L + partialPayment.Id; valid.Signature = Fixture.Sign(valid);
        Assert(await fixture.Settlement.ProcessAsync(valid) && await fixture.Settlement.ProcessAsync(valid), "valid payment with H=D/G known settles and replay is stable");
        var summary = await OrderMoneyDisplay.BuildAsync(db, fixture.Settlement, await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == partial.Order.IdOrder));
        Assert(summary.GoodsAmount == 100000 && summary.RedeemedAmount == 10000 && summary.PreviewRedeemAmount == 0 && summary.RecordedAmount == 90000 &&
            await db.tblPointHistory.CountAsync(h => h.ReferenceId == partial.Order.IdOrder && h.ChangeType == "Use") == 1,
            "confirmed points and received net money are distinct and Use is not doubled");
        var cartBefore = await Snapshot(db);
        using (var fixtureCart = await guest.PostAsync("/__checks/money-cart", new StringContent(JsonSerializer.Serialize(new[]
            { new CartItem { IdMenuItem = item.IdMenuItem, Quantity = 1, Price = 80000 } }))))
            Assert(fixtureCart.StatusCode == HttpStatusCode.NoContent, "fixture installs legacy cart with unknown original snapshot");
        using (var oldCart = await Post(guest, "/Cart/PlaceOrder", new() { ["Email"] = "bo03@example.invalid" }))
            Assert(oldCart.StatusCode == HttpStatusCode.BadRequest && cartBefore == await Snapshot(db), "legacy Cart missing original price cannot write any customer/booking/order");
        using (var clearCart = await guest.PostAsync("/__checks/money-cart", new StringContent("[]"))) { }
        var expensive = new tblMenuItem { IdCategory = 1, Title = "BO03 original overflow", Price = int.MaxValue, PriceSale = 1,
            IsActive = true, CreatedDate = DateTime.Now, ModifiedDate = DateTime.Now };
        db.Add(expensive); await db.SaveChangesAsync();
        using (var overflow = await guest.PostAsync("/Cart/AddToCart", new FormUrlEncodedContent(new Dictionary<string, string> { ["id"] = expensive.IdMenuItem.ToString(), ["quantity"] = "2" })))
            Assert(overflow.StatusCode == HttpStatusCode.BadRequest && await guest.GetStringAsync("/__checks/money-cart") == "[]", "original subtotal overflow rejected even when discounted total fits int");
        var paidLegacy = await Order(db, item.IdMenuItem, 1); paidLegacy.Order.PaymentTime = DateTime.Now; paidLegacy.Detail.OriginalPrice = null;
        await db.SaveChangesAsync(); db.ChangeTracker.Clear(); var beforeLegacy = await Snapshot(db);
        using (var complete = await Post(admin, "/Admin/Bookings/CompleteOrder", new() { ["BookingId"] = paidLegacy.Order.IdBooking.ToString()!, ["AmountGiven"] = "0", ["PaymentMethod"] = "Tiền mặt" }))
            Assert(!await JsonOk(complete) && beforeLegacy == await Snapshot(db),
                "paid legacy service missing a price snapshot requires reconciliation and is not charged again");
        Console.WriteLine($"Completed {httpCount} BO03 HTTP checks; failures=0, skips=0.");
    }

    private sealed class FailMoneySave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken token = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<tblOrder_detail>().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
                throw new DbUpdateException("BO03 isolated test detail/header save failure.");
            return ValueTask.FromResult(result);
        }
    }
    private sealed class PauseOrderLock : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand cmd, CommandExecutedEventData data, int result, CancellationToken token = default)
        {
            if (cmd.CommandText.Contains("FROM [tblOrder] WITH (UPDLOCK, HOLDLOCK)"))
            { Entered.TrySetResult(); await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), token); }
            return result;
        }
    }
    public static async Task RunSqlAsync(DbContextOptions<KDContext> options)
    {
        await using var db = new KDContext(options);
        db.AddRange(new tblBooking_status(), new tblBooking_status(), new tblBooking_status(), new tblBooking_status());
        var category = new tblMenuCategory { Title = "BO03 SQL" }; db.Add(category); await db.SaveChangesAsync();
        var item = new tblMenuItem { IdCategory = category.IdCategory, Title = "BO03 SQL dish", Price = 100000, PriceSale = 80000, IsActive = true };
        db.Add(item); await db.SaveChangesAsync();
        var legacy = await Order(db, item.IdMenuItem); legacy.Detail.OriginalPrice = null; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var migration = new AddOrderOriginalPriceSnapshot();
        var generator = db.GetService<IMigrationsSqlGenerator>();
        foreach (var command in generator.Generate(migration.DownOperations, db.Model)) await db.Database.ExecuteSqlRawAsync(command.CommandText);
        var beforeUp = await Rows<tblOrder>(db);
        foreach (var command in generator.Generate(migration.UpOperations, db.Model)) await db.Database.ExecuteSqlRawAsync(command.CommandText);
        Assert(beforeUp == await Rows<tblOrder>(db) && (await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.Id == legacy.Detail.Id)).OriginalPrice == null,
            "migration Up adds nullable snapshot without catalog/header/history backfill", true);
        Assert(migration.UpOperations.Count == 1 && migration.DownOperations.Count == 1 &&
            db.Model.FindEntityType(typeof(tblOrder_detail))!.FindProperty(nameof(tblOrder_detail.OriginalPrice))!.IsNullable,
            "migration is one nullable int column only; Down removes that column", true);
        var knownZero = await Order(db, item.IdMenuItem);
        knownZero.Detail.OriginalPrice = 0; knownZero.Detail.PriceSale = 0; knownZero.Detail.Amount = 0;
        knownZero.Order.OriginalAmount = 0; knownZero.Order.TotalAmount = 0; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var zeroLine = await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.Id == knownZero.Detail.Id);
        Assert(zeroLine.OriginalPrice == 0 && OrderMoney.Totals(new[] { zeroLine }) == (0, 0) && OrderMoney.CatalogPrice(100000, 0) == 100000,
            "SQL known-zero historical snapshot stays distinct from unknown NULL and catalog sale=0 still uses base", true);
        var empty = new tblBooking { IdBranch = 1, IdStatus = 1, isActive = true, BookingDate = DateTime.Today }; db.Add(empty); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        await using (var add = new KDContext(options))
            Assert(Success(await Admin(add).AddMenuItem(new() { BookingId = empty.IdBooking, MenuItemId = item.IdMenuItem, Quantity = 1 })), "SQL add stores snapshot and header in one transaction", true);
        var order = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdBooking == empty.IdBooking);
        var detail = await db.tblOrder_detail.AsNoTracking().SingleAsync(d => d.IdOrder == order.IdOrder);
        Assert(order.TotalAmount == 80000 && order.OriginalAmount == 100000 && detail.OriginalPrice == 100000, "SQL exact G/H storage for discounted line", true);
        foreach (var action in new[] { "Add", "Update", "Remove" })
        {
            var before = await Snapshot(db);
            await using var failing = new KDContext(new DbContextOptionsBuilder<KDContext>(options).AddInterceptors(new FailMoneySave()).Options);
            var response = action == "Add" ? await Admin(failing).AddMenuItem(new() { BookingId = empty.IdBooking, MenuItemId = item.IdMenuItem, Quantity = 1 }) :
                await Admin(failing).UpdateOrderItem(new() { DetailId = detail.Id, Quantity = 2, Remove = action == "Remove" });
            Assert(!Success(response) && before == await Snapshot(db), "SQL " + action + " save failure rolls back both header and details", true);
        }
        var gate = new PauseOrderLock();
        await using (var first = new KDContext(new DbContextOptionsBuilder<KDContext>(options).AddInterceptors(gate).Options))
        await using (var second = new KDContext(options))
        {
            var firstTask = Admin(first).UpdateOrderItem(new() { DetailId = detail.Id, Quantity = 2 });
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var secondTask = Admin(second).AddMenuItem(new() { BookingId = empty.IdBooking, MenuItemId = item.IdMenuItem, Quantity = 1 });
            try { Assert(await Task.WhenAny(secondTask, Task.Delay(200)) != secondTask, "second SQL writer waits for first Order lock", true); }
            finally { gate.Release.TrySetResult(); }
            Assert(Success(await firstTask.WaitAsync(TimeSpan.FromSeconds(15))) && Success(await secondTask.WaitAsync(TimeSpan.FromSeconds(15))), "both serialized writers succeed", true);
        }
        order = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == order.IdOrder);
        var lines = await db.tblOrder_detail.AsNoTracking().Where(d => d.IdOrder == order.IdOrder).ToListAsync();
        Assert(order.TotalAmount == 240000 && order.OriginalAmount == 300000 && OrderMoney.Totals(lines) == (240000, 300000), "serialized writers preserve final D=H and exact G, no lost header update", true);
        var invalidHeader = await db.tblOrder.SingleAsync(o => o.IdOrder == order.IdOrder); invalidHeader.TotalAmount = 1; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var corruptBefore = await Snapshot(db);
        await using (var cash = new KDContext(options))
            Assert(!Success(await Admin(cash).CompleteOrder(new() { BookingId = empty.IdBooking, AmountGiven = 500000, PaymentMethod = "Tiền mặt" })) &&
                corruptBefore == await Snapshot(db), "SQL cash refuses header mismatch without silently repairing", true);
        async Task<string> StoredSaleRows()
        {
            await db.Database.OpenConnectionAsync();
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT [Id],[IdOrder],[Quantity],[PriceSale],[Amount] FROM [tblOrder_detail] ORDER BY [Id]";
                await using var reader = await command.ExecuteReaderAsync();
                var rows = new List<string>();
                while (await reader.ReadAsync()) rows.Add(string.Join("/", Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetValue(i).ToString())));
                return string.Join("|", rows);
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }
        var saleBeforeDown = await StoredSaleRows(); var headersBeforeDown = await Rows<tblOrder>(db);
        foreach (var command in generator.Generate(migration.DownOperations, db.Model)) await db.Database.ExecuteSqlRawAsync(command.CommandText);
        Assert(headersBeforeDown == await Rows<tblOrder>(db) && saleBeforeDown == await StoredSaleRows(), "Down preserves old sale/detail/header columns even after new snapshots were populated", true);
        foreach (var command in generator.Generate(migration.UpOperations, db.Model)) await db.Database.ExecuteSqlRawAsync(command.CommandText);
        Assert((await db.tblOrder_detail.AsNoTracking().Where(d => d.IdOrder == order.IdOrder).ToListAsync()).All(d => d.OriginalPrice == null),
            "Down/Up cannot recover original snapshots: rollback data-loss risk is explicit, no inferred backfill", true);
        Console.WriteLine($"Completed {sqlCount} BO03 SQL checks; failures=0, skips=0.");
    }
    private static bool Success(IActionResult result) => result is JsonResult json && JsonSerializer.SerializeToElement(json.Value).GetProperty("success").GetBoolean();
}
