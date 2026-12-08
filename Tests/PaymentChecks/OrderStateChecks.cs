using System.Data.Common;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

internal static class OrderStateChecks
{
    private static int httpCount, sqlCount;
    private static void Assert(bool ok, string name, bool sql = false)
    {
        if (!ok) throw new Exception("BO02 FAILED: " + name);
        Console.WriteLine($"BO02 {(sql ? "SQL" : "HTTP")} PASS {(sql ? ++sqlCount : ++httpCount)}: {name}");
    }
    private static bool Success(IActionResult result) => result is JsonResult json &&
        JsonSerializer.SerializeToElement(json.Value).TryGetProperty("success", out var p) && p.GetBoolean();
    private static async Task<string> Rows<T>(KDContext db) where T : class => JsonSerializer.Serialize(
        (await db.Set<T>().AsNoTracking().ToListAsync()).Select(e => JsonSerializer.Serialize(db.Entry(e).Properties
            .OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue))).OrderBy(s => s));
    private static async Task<string> Snapshot(KDContext db) => string.Join("|", await Rows<tblBooking>(db), await Rows<tblOrder>(db),
        await Rows<tblOrder_detail>(db), await Rows<tblMomoPayment>(db), await Rows<tblMembershipCard>(db), await Rows<tblPointHistory>(db), await Rows<tblTable>(db));
    private static BookingsController Admin(KDContext db) => new(db, NullLogger<BookingsController>.Instance, new NoNotifications(),
        new MomoSettlementService(db, Fixture.Gateway(), new MembershipService(db)))
        { ControllerContext = new ControllerContext { HttpContext = Fixture.CashierContext(1) }, Url = new TestUrlHelper() };
    private static async Task<(tblBooking Booking, tblOrder Order, tblOrder_detail Detail)> Create(KDContext db, int menuId, int? customer = null)
    {
        var booking = new tblBooking { IdBranch = 1, IdCustomer = customer, IdStatus = 1, isActive = true, BookingDate = DateTime.Today, TimeSlot = "BO02" };
        var order = new tblOrder { Booking = booking, IdCustomer = customer, Status = 1, TotalAmount = 100000, OriginalAmount = 100000,
            OrderDate = DateTime.Now, TimeIn = DateTime.Now, PaymentMethod = "Chưa xác định" };
        var detail = new tblOrder_detail { Order = order, IdMenuItem = menuId, Quantity = 1, OriginalPrice = 100000, PriceSale = 100000, Amount = 100000 };
        db.Add(detail); await db.SaveChangesAsync(); return (booking, order, detail);
    }
    private static tblMomoPayment Payment(tblOrder order, MomoPaymentState state) => new()
    {
        Order = order, PartnerCode = "test-partner", RequestId = Guid.NewGuid().ToString("N"), MomoOrderId = Guid.NewGuid().ToString("N"),
        OrderInfo = "Test order", Amount = 100000, OrderTotal = 100000, PaymentMethod = "Ví MoMo", State = state
    };

    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        var db = fixture.Db; db.ChangeTracker.Clear();
        var item = new tblMenuItem { IdCategory = 1, Title = "BO02 dish", Price = 100000, PriceSale = 0, IsActive = true, CreatedDate = DateTime.Now, ModifiedDate = DateTime.Now };
        db.Add(item); db.Add(new tblBooking_status { IdStatus = 99, StatusName = "Unknown fixture" }); await db.SaveChangesAsync();
        using var admin = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false }) { BaseAddress = new Uri(url) };
        await admin.GetAsync("/__checks/login/3");
        async Task<HttpResponseMessage> Post(string action, Dictionary<string, string> fields)
        {
            var html = await admin.GetStringAsync("/Admin/Menu");
            fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            return await admin.PostAsync("/Admin/Bookings/" + action, new FormUrlEncodedContent(fields));
        }
        foreach (var state in new[] { "open", "failed", "pending", "received", "review", "paid-open", "paid-closed", "unpaid-closed", "cancelled",
            "inactive", "unknown-booking", "null-booking-status", "unknown-order", "unknown-payment", "succeeded-unpaid", "customer-mismatch", "multiple-orders" })
        {
            var f = await Create(db, item.IdMenuItem, 1);
            if (state.StartsWith("paid")) { f.Order.PaymentTime = DateTime.Now; f.Order.PaymentMethod = "Ví MoMo"; f.Order.PointsRedeemed = 50; f.Order.RedeemAmount = 50000; f.Order.PointsEarned = 5; }
            if (state.EndsWith("closed")) f.Order.TimeOut = DateTime.Now;
            if (state == "paid-closed") { f.Booking.IdStatus = 4; f.Booking.isActive = false; }
            if (state == "cancelled") f.Booking.IdStatus = 3;
            if (state == "inactive") f.Booking.isActive = false;
            if (state == "unknown-booking") f.Booking.IdStatus = 99;
            if (state == "null-booking-status") f.Booking.IdStatus = null;
            if (state == "unknown-order") f.Order.Status = 99;
            if (state == "customer-mismatch") f.Order.IdCustomer = null;
            if (state == "multiple-orders") db.Add(new tblOrder { IdBooking = f.Booking.IdBooking, IdCustomer = 1, OrderDate = DateTime.Now });
            var ps = state switch { "failed" => MomoPaymentState.Failed, "pending" => MomoPaymentState.Pending, "received" => MomoPaymentState.PaymentReceived,
                "review" => MomoPaymentState.NeedsReview, "unknown-payment" => (MomoPaymentState)99, _ => (MomoPaymentState?)null };
            if (state == "succeeded-unpaid") ps = MomoPaymentState.Succeeded;
            if (ps.HasValue) db.Add(Payment(f.Order, ps.Value));
            await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            foreach (var action in new[] { "Add", "Update", "Remove" })
            {
                var before = await Snapshot(db);
                using var response = await Post(action == "Add" ? "AddMenuItem" : "UpdateOrderItem", action == "Add"
                    ? new() { ["BookingId"] = f.Booking.IdBooking.ToString(), ["MenuItemId"] = item.IdMenuItem.ToString(), ["Quantity"] = "1" }
                    : new() { ["DetailId"] = f.Detail.Id.ToString(), ["Quantity"] = "2", ["Remove"] = (action == "Remove").ToString() });
                if (state is not ("open" or "failed"))
                    Assert(response.StatusCode == HttpStatusCode.Conflict && before == await Snapshot(db), state + " " + action + ": denied and exact business/payment snapshot preserved");
                else
                {
                    using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    Assert(response.IsSuccessStatusCode && json.RootElement.GetProperty("success").GetBoolean(), state + " " + action + " accepted by MVC");
                    var rows = await db.tblOrder_detail.AsNoTracking().Where(d => d.IdOrder == f.Order.IdOrder).ToListAsync();
                    Assert(action switch { "Add" => rows.Count == 2 && rows.All(d => d.Amount == 100000), "Update" => rows.Single(d => d.Id == f.Detail.Id).Amount == 200000,
                        _ => rows.Count == 1 && rows.All(d => d.Id != f.Detail.Id) }, state + " " + action + " persists expected detail values");
                    var expectedTotal = action switch { "Add" => 200000, "Update" => 300000, _ => 100000 };
                    var header = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == f.Order.IdOrder);
                    Assert(header.TotalAmount == expectedTotal && header.OriginalAmount == expectedTotal, "BO03 synchronizes both header totals on the same Order");
                }
            }
            if (state is "paid-open" or "pending" or "review")
            {
                var html = await admin.GetStringAsync("/Admin/Bookings/CurrentOrder?bookingId=" + f.Booking.IdBooking);
                Assert(html.Contains("data-item-edit-state=\"locked\"") && Regex.IsMatch(html, "data-action=\"add-menu\"[^>]*disabled") &&
                    !Regex.IsMatch(html, "data-action=\"assign-table\"[^>]*disabled"), state + ": UI locks only item editing, transfer remains enabled");
            }
        }
        // Current paid service remains payable-complete and movable, preserving legacy table synchronization behavior.
        var paid = await Create(db, item.IdMenuItem, 1);
        paid.Order.PaymentTime = new DateTime(2026, 1, 1); paid.Order.PaymentMethod = "Ví MoMo";
        paid.Order.PointsRedeemed = 50; paid.Order.RedeemAmount = 50000; paid.Order.PointsEarned = 5;
        var receipt = Payment(paid.Order, MomoPaymentState.Succeeded); receipt.Amount = 50000; receipt.RedeemAmount = 50000; receipt.RedeemPoints = 50; receipt.TransId = 2929292929;
        var area = new tblArea { AreaName = "BO02 area", IdBranch = 1, isActive = true };
        var oldTable = new tblTable { TableName = "BO02 old", isActive = true, Area = area };
        var newTable = new tblTable { TableName = "BO02 new", isActive = true, Area = area };
        paid.Booking.IdBranch = 1;
        db.AddRange(receipt, oldTable, newTable); await db.SaveChangesAsync();
        paid.Booking.IdTable = oldTable.IdTable; paid.Order.IdTable = oldTable.IdTable; await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var oldOrder = await Rows<tblOrder>(db); var oldDetails = await Rows<tblOrder_detail>(db); var oldLedger = await Rows<tblMomoPayment>(db);
        var oldCard = await Rows<tblMembershipCard>(db); var oldPoints = await Rows<tblPointHistory>(db);
        using (var transfer = await Post("AssignTable", new() { ["BookingId"] = paid.Booking.IdBooking.ToString(), ["TableId"] = newTable.IdTable.ToString() }))
            Assert(transfer.IsSuccessStatusCode && JsonDocument.Parse(await transfer.Content.ReadAsStringAsync()).RootElement.GetProperty("success").GetBoolean(), "paid-open transfer accepted");
        Assert((await db.tblBooking.AsNoTracking().SingleAsync(b => b.IdBooking == paid.Booking.IdBooking)).IdTable == newTable.IdTable && oldOrder == await Rows<tblOrder>(db) &&
            oldDetails == await Rows<tblOrder_detail>(db) && oldLedger == await Rows<tblMomoPayment>(db), "transfer changes Booking/table only, preserves legacy Order.IdTable and all payment/detail data");
        using (var complete = await Post("CompleteOrder", new() { ["BookingId"] = paid.Booking.IdBooking.ToString(), ["AmountGiven"] = "0", ["PaymentMethod"] = "Tiền mặt" }))
            Assert(complete.StatusCode == HttpStatusCode.Conflict, "prepaid legacy transfer without matching history requires reconciliation");
        var final = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == paid.Order.IdOrder);
        Assert(!final.TimeOut.HasValue && final.PaymentTime == paid.Order.PaymentTime && final.PaymentMethod == "Ví MoMo" && final.RedeemAmount == 50000 && final.PointsRedeemed == 50 && final.PointsEarned == 5 &&
            oldCard == await Rows<tblMembershipCard>(db) && oldPoints == await Rows<tblPointHistory>(db) && oldLedger == await Rows<tblMomoPayment>(db) && oldDetails == await Rows<tblOrder_detail>(db), "Complete preserves time/method/redemption/points/receipt/detail");
        var closed = await Snapshot(db);
        using (var repeat = await Post("CompleteOrder", new() { ["BookingId"] = paid.Booking.IdBooking.ToString(), ["AmountGiven"] = "0", ["PaymentMethod"] = "Tiền mặt" }))
            Assert(repeat.StatusCode == HttpStatusCode.Conflict && closed == await Snapshot(db), "repeated rejection preserves all business data");
        Console.WriteLine($"Completed {httpCount} BO02 HTTP assertions; failures=0, skips=0.");
    }

    // These interceptors coordinate actual SQL locks on independent connections, not fake mutexes.
    private sealed class LockGate(bool pause, bool booking = false) : DbCommandInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int seen;
        private bool IsOrderLock(DbCommand cmd) => cmd.CommandText.Contains(booking
            ? "FROM [tblBooking] WITH (UPDLOCK, HOLDLOCK)" : "FROM [tblOrder] WITH (UPDLOCK, HOLDLOCK)");
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!pause && IsOrderLock(command)) Entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (pause && IsOrderLock(command) && Interlocked.Exchange(ref seen, 1) == 0)
            {
                Entered.TrySetResult(); await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }

    public static async Task RunSqlAsync(DbContextOptions<KDContext> options)
    {
        await using var db = new KDContext(options);
        db.AddRange(new tblBooking_status { StatusName = "Chưa nhận bàn" }, new tblBooking_status { StatusName = "Đã nhận bàn" },
            new tblBooking_status { StatusName = "Đã hủy" }, new tblBooking_status { StatusName = "Đã hoàn thành" });
        var category = new tblMenuCategory { Title = "BO02 SQL" }; db.Add(category); await db.SaveChangesAsync();
        var item = new tblMenuItem { IdCategory = category.IdCategory, Title = "BO02", Price = 100000, PriceSale = 0, IsActive = true };
        db.Add(item); await db.SaveChangesAsync();
        foreach (var mode in new[] { "cash-first", "ipn-first", "points-first", "edit-first" })
        foreach (var action in new[] { "Add", "Update", "Remove" })
        {
            tblCustomer? customer = null;
            if (mode == "points-first")
            {
                customer = new tblCustomer { FullName = "BO02 SQL member", IsActive = true };
                db.Add(new tblMembershipCard { Customer = customer, CardNumber = Guid.NewGuid().ToString("N")[..20], Points = 100, Status = "Active" });
                await db.SaveChangesAsync();
            }
            var f = await Create(db, item.IdMenuItem, customer?.IdCustomer);
            tblMomoPayment? receipt = null;
            if (mode == "ipn-first") { receipt = Payment(f.Order, MomoPaymentState.Pending); db.Add(receipt); await db.SaveChangesAsync(); }
            db.ChangeTracker.Clear(); var originalDetails = await Rows<tblOrder_detail>(db);
            var first = new LockGate(true); var second = new LockGate(false);
            var editGate = mode == "edit-first" ? first : second; var payGate = mode == "edit-first" ? second : first;
            await using var editDb = new KDContext(new DbContextOptionsBuilder<KDContext>(options).AddInterceptors(editGate).Options);
            await using var payDb = new KDContext(new DbContextOptionsBuilder<KDContext>(options).AddInterceptors(payGate).Options);
            Task<IActionResult> Edit() => action == "Add" ? Admin(editDb).AddMenuItem(new() { BookingId = f.Booking.IdBooking, MenuItemId = item.IdMenuItem, Quantity = 1 }) :
                Admin(editDb).UpdateOrderItem(new() { DetailId = f.Detail.Id, Quantity = 2, Remove = action == "Remove" });
            async Task<bool> Pay()
            {
                if (mode == "points-first")
                {
                    var http = new DefaultHttpContext { Session = new MemorySession() }; OrderAccess.GrantCreatedOrder(http.Session, f.Order.IdOrder);
                    var membership = new MembershipService(payDb);
                    var cart = new CartController(payDb, Fixture.Gateway(), membership, NullLogger<CartController>.Instance,
                        new MomoSettlementService(payDb, Fixture.Gateway(), membership))
                    { ControllerContext = new ControllerContext { HttpContext = http }, Url = new TestUrlHelper(), TempData = new TempDataDictionary(http, new MemoryTempData()) };
                    var result = await cart.ConfirmPayment(f.Order.IdOrder, "MOMO", 100);
                    return result is RedirectToActionResult { ActionName: "Success" };
                }
                if (receipt == null) return Success(await Admin(payDb).CompleteOrder(new() { BookingId = f.Booking.IdBooking, AmountGiven = 500000, PaymentMethod = "Tiền mặt" }));
                var callback = Fixture.Callback(); callback.RequestId = receipt.RequestId; callback.OrderId = receipt.MomoOrderId;
                callback.TransId = 3100000000L + receipt.Id; callback.Signature = Fixture.Sign(callback);
                return await new MomoSettlementService(payDb, Fixture.Gateway(), new MembershipService(payDb)).ProcessAsync(callback);
            }
            Task<IActionResult>? editTask = null; Task<bool>? payTask = null;
            try
            {
                if (mode == "edit-first") editTask = Edit(); else payTask = Pay();
                await first.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                if (mode == "edit-first") payTask = Pay(); else editTask = Edit();
                await second.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var waiting = mode == "edit-first" ? (Task)payTask! : editTask!;
                Assert(await Task.WhenAny(waiting, Task.Delay(150)) != waiting, mode + " " + action + ": second SQL Order lock actually waits", true);
            }
            finally { first.Release.TrySetResult(); }
            var edited = await editTask!.WaitAsync(TimeSpan.FromSeconds(15)); var paidOk = await payTask!.WaitAsync(TimeSpan.FromSeconds(15));
            Assert(paidOk && (mode == "edit-first" ? Success(edited) : edited is ConflictObjectResult), mode + " " + action + ": lock winner commits, edit cannot cross locked state", true);
            var persisted = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == f.Order.IdOrder);
            Assert(persisted.PaymentTime.HasValue && (mode == "edit-first" || originalDetails == await Rows<tblOrder_detail>(db)), mode + " " + action + ": payment stored, locked detail snapshot unchanged", true);
            if (mode == "ipn-first") Assert((await db.tblMomoPayment.AsNoTracking().SingleAsync(p => p.Id == receipt!.Id)).State == MomoPaymentState.Succeeded,
                "real SQL IPN receipt applied, no partial ledger state", true);
            if (mode == "points-first") Assert(persisted.RedeemAmount == 100000 && persisted.PointsRedeemed == 100 &&
                (await db.tblMembershipCard.AsNoTracking().SingleAsync(c => c.IdCustomer == customer!.IdCustomer)).Points == 0 &&
                await db.tblPointHistory.CountAsync(h => h.ReferenceId == persisted.IdOrder && h.ChangeType == "Use") == 1,
                "real ConfirmPayment uses points exactly once, edit cannot change paid detail", true);
        }
        // Missing Order: both writers coordinate on Booking, never create a second Order.
        foreach (var checkInFirst in new[] { false, true })
        {
            var table = new tblTable { TableName = "BO02 create race", isActive = true };
            table.Area = new tblArea { IdBranch = 1, isActive = true };
            var booking = new tblBooking { IdBranch = 1, Table = table, isActive = true, IdStatus = 1, BookingDate = DateTime.Today };
            db.Add(booking); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
            var first = new LockGate(true, true); var second = new LockGate(false, true);
            await using var addDb = new KDContext(new DbContextOptionsBuilder<KDContext>(options).AddInterceptors(checkInFirst ? second : first).Options);
            await using var inDb = new KDContext(new DbContextOptionsBuilder<KDContext>(options).AddInterceptors(checkInFirst ? first : second).Options);
            Task<IActionResult> Add() => Admin(addDb).AddMenuItem(new() { BookingId = booking.IdBooking, MenuItemId = item.IdMenuItem, Quantity = 1 });
            Task<IActionResult> CheckIn() => Admin(inDb).CheckIn(booking.IdBooking);
            Task<IActionResult>? addTask = null, inTask = null;
            try
            {
                if (checkInFirst) inTask = CheckIn(); else addTask = Add();
                await first.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                if (checkInFirst) addTask = Add(); else inTask = CheckIn();
                await second.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally { first.Release.TrySetResult(); }
            var added = await addTask!.WaitAsync(TimeSpan.FromSeconds(15)); var checkedIn = await inTask!.WaitAsync(TimeSpan.FromSeconds(15));
            Assert(Success(checkedIn) && (checkInFirst ? added is ConflictObjectResult : Success(added)), "CheckIn/create Add race uses Booking lock; loser reloads safely", true);
            var created = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdBooking == booking.IdBooking);
            Assert(created.TimeIn.HasValue && await db.tblOrder_detail.CountAsync(d => d.IdOrder == created.IdOrder) == (checkInFirst ? 0 : 1),
                "CheckIn/create race persists exactly one Order, no extra partial detail", true);
        }
        // Existing CheckIn/assignment may hold Booking X. NOWAIT avoids an inverted Order->Booking wait.
        var blocked = await Create(db, item.IdMenuItem); db.ChangeTracker.Clear(); var unchanged = await Snapshot(db);
        await using (var holdDb = new KDContext(options))
        await using (var hold = await holdDb.Database.BeginTransactionAsync())
        {
            await holdDb.Database.ExecuteSqlInterpolatedAsync($"SELECT [IdBooking] FROM [tblBooking] WITH (XLOCK,HOLDLOCK) WHERE [IdBooking]={blocked.Booking.IdBooking}");
            await using var edit = new KDContext(options);
            var result = await Admin(edit).UpdateOrderItem(new() { DetailId = blocked.Detail.Id, Quantity = 2 }).WaitAsync(TimeSpan.FromSeconds(5));
            Assert(result is ObjectResult { StatusCode: 503 }, "Booking X conflict returns 503 without an inverted wait/deadlock", true);
            await hold.RollbackAsync();
        }
        Assert(unchanged == await Snapshot(db), "Booking lock conflict changes no business/payment rows", true);
        Console.WriteLine($"Completed {sqlCount} BO02 SQL assertions; failures=0, skips=0; deterministic Order-lock interleavings.");
    }
}
