using System.Data.Common;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Migrations;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Logging.Abstractions;

internal static class OrderVoidChecks
{
    public static async Task RunHttpAsync(string url, Fixture fixture)
    {
        CheckMigration();
        var db = fixture.Db;
        var area = new tblArea { IdBranch = 1, isActive = true };
        var otherBranch = new tblBranch { IsActive = true };
        var item = new tblMenuItem { Title = "Void test dish", Price = 100000, IsActive = true,
            Category = new tblMenuCategory { Title = "Void test" }, CreatedDate = DateTime.Now, ModifiedDate = DateTime.Now };
        db.AddRange(area, otherBranch, item);
        var available = await db.tblTable_status.SingleAsync(s => s.StatusName == "Bàn trống");
        await db.SaveChangesAsync();

        tblBooking Booking(int status = 2) => new()
        {
            IdBranch = 1, IdStatus = status, isActive = status is 1 or 2, BookingDate = DateTime.Today,
            Table = new tblTable { IdArea = area.IdArea, isActive = true, IdStatus = available.IdStatus },
            ServiceStartedAtUtc = status == 2 ? DateTime.UtcNow.AddHours(-1) : null
        };
        tblOrder Order(tblBooking? booking = null)
        {
            var order = new tblOrder { Booking = booking ?? Booking(), OrderDate = DateTime.Now, Status = 1,
                IsPristineDraft = true, OriginalAmount = 0, TotalAmount = 0 };
            db.Add(order);
            return order;
        }
        void AddItem(tblOrder order)
        {
            order.IsPristineDraft = false;
            order.OriginalAmount = order.TotalAmount = 100000;
            db.Add(new tblOrder_detail { Order = order, IdMenuItem = item.IdMenuItem, Quantity = 1, PriceSale = 100000,
                OriginalPrice = 100000, Amount = 100000 });
        }
        tblOrder WithReceipt(MomoPaymentState state)
        {
            var order = Order();
            var key = Guid.NewGuid().ToString("N");
            db.Add(new tblMomoPayment { Order = order, RequestId = key, MomoOrderId = key,
                PartnerCode = "fixture", State = state, Amount = 1000 });
            return order;
        }

        var valid = Order(Booking(1));
        var sibling = Order(valid.Booking);
        AddItem(sibling);
        var withItems = Order(); AddItem(withItems);
        var paid = Order(); AddItem(paid);
        paid.PaymentTime = DateTime.Now;
        paid.PaymentMethod = "Tiền mặt";
        paid.TotalCost = 100000;
        var pending = WithReceipt(MomoPaymentState.Pending);
        var received = WithReceipt(MomoPaymentState.PaymentReceived);
        var review = WithReceipt(MomoPaymentState.NeedsReview);
        var unknownReceipt = WithReceipt((MomoPaymentState)99);
        var failed = WithReceipt(MomoPaymentState.Failed);
        var legacy = Order(); legacy.IsPristineDraft = null;
        var inconsistent = Order(); inconsistent.TotalAmount = 1;
        var closed = Order(Booking(4));
        var cancelled = Order(Booking(3));
        var foreign = Order(); foreign.Booking.IdBranch = otherBranch.IdBranch;
        var withHistory = Order();
        var historyCard = new tblMembershipCard { Customer = new tblCustomer { FullName = "Void fixture member" }, CardNumber = "VOID-TEST" };
        db.Add(historyCard);
        var rollback = Order();
        var addRace = Order();
        var settleRace = Order();
        var finishRace = Order();
        var cancelAfterVoid = Order(Booking(1));
        var provenanceBooking = Booking(1);
        var inconsistentVoid = Order();
        AddItem(inconsistentVoid);
        inconsistentVoid.VoidedAtUtc = DateTime.UtcNow;
        inconsistentVoid.VoidedByUserId = 3;
        inconsistentVoid.VoidReason = "fixture inconsistent with items";
        db.Add(provenanceBooking);
        await db.SaveChangesAsync();
        db.Add(new tblPointHistory { IdCard = historyCard.IdCard, ReferenceId = withHistory.IdOrder, ChangeType = "Use", Points = 1 });
        db.Add(new tblPointHistory { IdCard = historyCard.IdCard, ReferenceId = withHistory.IdOrder, ChangeType = "Earn", Points = 1 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using var first = await BookingCancellationChecks.LoginAsync(url, 3);
        using var second = await BookingCancellationChecks.LoginAsync(url, 93);
        var token = await BookingCancellationChecks.TokenAsync(first);
        var secondToken = await BookingCancellationChecks.TokenAsync(second);
        var page = await first.GetStringAsync(PageUrl(valid));
        Require(page.Contains("""id="voidOrderForm""") && page.Contains("""name="reason""") &&
            page.Contains("__RequestVerificationToken"), "eligible Draft renders protected Void form");

        var snapshot = await SnapshotAsync(db);
        using var get = await first.GetAsync("/Admin/Bookings/VoidOrder?bookingId=" + valid.IdBooking + "&orderId=" + valid.IdOrder);
        using var csrf = await Post(first, "", "VoidOrder", valid, ("reason", "Void reason"));
        Require(get.StatusCode == HttpStatusCode.MethodNotAllowed && csrf.StatusCode == HttpStatusCode.BadRequest &&
            snapshot == await SnapshotAsync(db), "GET and missing antiforgery cannot write");
        await Denied(valid, "blank reason", HttpStatusCode.BadRequest, reason: "  ");
        await Denied(valid, "overlong reason", HttpStatusCode.BadRequest, reason: new string('x', 501));
        await Denied(withItems, "items without preparation evidence");
        await Denied(paid, "paid Order");
        await Denied(pending, "pending");
        await Denied(received, "payment received");
        await Denied(review, "needs review");
        await Denied(unknownReceipt, "unknown receipt");
        await Denied(failed, "previous payment request");
        await Denied(legacy, "legacy empty without draft provenance");
        await Denied(inconsistent, "unknown financial state");
        await Denied(withHistory, "Use/Earn history");
        await Denied(closed, "finished Booking");
        await Denied(cancelled, "cancelled Booking");
        await Denied(foreign, "unassigned branch", HttpStatusCode.Forbidden);
        await Denied(valid, "Order under wrong Booking", HttpStatusCode.NotFound,
            bookingId: withItems.IdBooking);

        using (var response = await Void(first, token, valid, "  Void fixture reason  "))
            Require(await Success(response), "empty Draft voided");
        var audit = await Read(db, valid);
        var expectedSibling = await Read(db, sibling);
        Require(audit.VoidedAtUtc.HasValue && audit.VoidedByUserId == 3 && audit.VoidReason == "Void fixture reason" &&
            audit.PaymentTime == null && expectedSibling.HasVoidMarker == false && expectedSibling.TotalAmount == 100000 &&
            await db.tblBooking.AnyAsync(b => b.IdBooking == valid.IdBooking && b.isActive && b.IdStatus == 1) &&
            await db.tblTables.AnyAsync(t => t.IdTable == valid.Booking.IdTable && t.IdStatus == available.IdStatus),
            "audit persisted on target and preserves sibling, Booking and table");
        using (var replay = await Void(second, secondToken, valid, "Different reason"))
            Require(await Success(replay, "alreadyVoided"), "retry succeeds without rewriting the audit");
        var replayed = await Read(db, valid);
        Require(replayed.VoidedAtUtc == audit.VoidedAtUtc && replayed.VoidedByUserId == audit.VoidedByUserId &&
            replayed.VoidReason == audit.VoidReason, "audit is stable across retry by a second actor");
        page = await first.GetStringAsync(PageUrl(valid));
        Require(page.Contains("""data-order-state="voided""") && !page.Contains("""id="voidOrderForm""") &&
            !page.Contains("""id="completeOrderBtn""") && !Regex.IsMatch(page, """<button[^>]*data-action="add-menu"""),
            "Voided UI has status and no edit or settlement buttons");

        snapshot = await SnapshotAsync(db);
        using var add = await Add(first, token, valid);
        using var settle = await Cash(first, token, valid);
        Require(!await Success(add) && !await Success(settle) && snapshot == await SnapshotAsync(db), "Voided Order denies Add and cash settlement");
        // Direct controller check uses a correctly granted guest Session and the real payment action.
        var cart = MembershipLockChecks.Controller(db, guestOrderId: valid.IdOrder);
        Require(await cart.ConfirmPayment(valid.IdOrder, "MOMO", 1) is RedirectToActionResult { ActionName: "Checkout" } &&
            cart.TempData["PaymentError"] is string error && error.Contains("đã huỷ", StringComparison.Ordinal) &&
            snapshot == await SnapshotAsync(db), "Voided order blocks ConfirmPayment after real OrderAccess");
        var existingDetail = await db.tblOrder_detail.Where(d => d.IdOrder == inconsistentVoid.IdOrder).Select(d => d.Id).SingleAsync();
        using (var update = await Post(first, token, "UpdateOrderItem", inconsistentVoid,
            ("detailId", existingDetail.ToString()), ("quantity", "2")))
            Require(!await Success(update) && snapshot == await SnapshotAsync(db),
                "legacy Order with a Void marker and existing details is guarded against update");

        var callback = Fixture.Callback();
        callback.RequestId = callback.OrderId = Guid.NewGuid().ToString("N");
        callback.TransId = 980001;
        callback.Signature = Fixture.Sign(callback);
        db.Add(new tblMomoPayment { IdOrder = inconsistentVoid.IdOrder, PartnerCode = callback.PartnerCode!,
            RequestId = callback.RequestId, MomoOrderId = callback.OrderId, OrderInfo = callback.OrderInfo!,
            Amount = 100000, OrderTotal = 100000, PaymentMethod = "Ví MoMo" });
        await db.SaveChangesAsync();
        var historyCount = await db.tblPointHistory.CountAsync();
        Require(await fixture.Settlement.ProcessAsync(callback) &&
            await db.tblMomoPayment.AnyAsync(p => p.IdOrder == inconsistentVoid.IdOrder &&
                p.State == MomoPaymentState.NeedsReview && p.TransId == callback.TransId) &&
            (await Read(db, inconsistentVoid)).PaymentTime == null &&
            await db.tblPointHistory.CountAsync() == historyCount,
            "verified anomalous receipt is retained for review and never settles a Voided Order");
        db.ChangeTracker.Clear();

        snapshot = await SnapshotAsync(db);
        var fault = new BeforeCommitFailure();
        await using (var faultDb = new KDContext(new DbContextOptionsBuilder<KDContext>()
            .UseSqlite(fixture.Connection.ConnectionString).AddInterceptors(fault).Options))
        {
            var controller = new BookingsController(faultDb, NullLogger<BookingsController>.Instance, new NoNotifications(),
                new MomoSettlementService(faultDb, Fixture.Gateway(), new MembershipService(faultDb)))
            {
                ControllerContext = new ControllerContext { HttpContext = Fixture.CashierContext(3) },
                Url = new TestUrlHelper()
            };
            Require(await controller.VoidOrder(rollback.IdBooking!.Value, rollback.IdOrder, "rollback") is ObjectResult { StatusCode: 503 } &&
                fault.Reached && snapshot == await SnapshotAsync(db), "pre-commit failure rolls back Void and audit");
        }
        using (var retry = await Void(first, token, rollback, "retry"))
            Require(await Success(retry) && (await Read(db, rollback)).VoidReason == "retry", "rollback followed by one successful Void");

        var addResults = await Race(() => Void(first, token, addRace, "race add"), () => Add(second, secondToken, addRace));
        var addRaceOrder = await Read(db, addRace);
        var hasItems = await db.tblOrder_detail.AnyAsync(d => d.IdOrder == addRace.IdOrder);
        Require(addResults.Left != addResults.Right && addRaceOrder.HasVoidMarker == addResults.Left &&
            hasItems == addResults.Right, "Void vs Add preserves a valid single outcome");
        var itemHistory = Order();
        await db.SaveChangesAsync();
        using (var added = await Add(first, token, itemHistory))
            Require(await Success(added) && (await Read(db, itemHistory)).IsPristineDraft == false,
                "first item write invalidates draft provenance atomically");
        var detailId = await db.tblOrder_detail.Where(d => d.IdOrder == itemHistory.IdOrder).Select(d => d.Id).SingleAsync();
        using (var removal = await Post(first, token, "UpdateOrderItem", itemHistory,
            ("detailId", detailId.ToString()), ("quantity", "1"), ("remove", "true")))
            Require(await Success(removal), "last item removed through MVC");
        await Denied(itemHistory, "once populated draft cannot become pristine");

        var settleResults = await Race(() => Void(first, token, settleRace, "race settle"), () => Cash(second, secondToken, settleRace));
        var settleRaceOrder = await Read(db, settleRace);
        Require(settleResults == (true, false) && settleRaceOrder.HasVoidMarker && settleRaceOrder.PaymentTime == null &&
            !await db.tblPointHistory.AnyAsync(h => h.ReferenceId == settleRace.IdOrder), "Void vs Settle leaves an unpaid audit without points");

        var finishResults = await Race(() => Void(first, token, finishRace, "race finish"),
            () => Post(second, secondToken, "FinishBooking", finishRace));
        Require(finishResults.Left && (await Read(db, finishRace)).HasVoidMarker, "Void vs Finish commits Void intact");
        if (!finishResults.Right)
        {
            Require(await db.tblBooking.AnyAsync(b => b.IdBooking == finishRace.IdBooking && b.IdStatus == 2),
                "Void alone does not finish Booking");
            using var finish = await Post(second, secondToken, "FinishBooking", finishRace);
            Require(await Success(finish), "Finish retry recognizes the verified Void");
        }
        Require(await db.tblBooking.AnyAsync(b => b.IdBooking == finishRace.IdBooking && b.IdStatus == 4),
            "only explicit Finish closes the Serving Booking");
        using (var response = await Void(first, token, cancelAfterVoid, "cancel later"))
            Require(await Success(response), "Reserved Draft may be voided");
        using (var response = await Post(first, token, "Cancel", cancelAfterVoid, ("reason", "Cancel after Void")))
            Require(await Success(response) && (await Read(db, cancelAfterVoid)).VoidReason == "cancel later",
                "explicit Cancel accepts a fully voided Reserved Booking and preserves Order audit");
        using (var checkIn = await Post(first, token, "CheckIn", new tblOrder { IdBooking = provenanceBooking.IdBooking }))
            Require(await Success(checkIn), "CheckIn creates first Draft using production writer");
        var freshDraft = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdBooking == provenanceBooking.IdBooking);
        Require(freshDraft.IsPristineDraft == true, "new empty Order carries draft provenance");
        using (var response = await Void(first, token, freshDraft, "unused draft"))
            Require(await Success(response), "production-created Draft can be voided through MVC");

        async Task Denied(tblOrder target, string name, HttpStatusCode status = HttpStatusCode.Conflict,
            string reason = "Decline fixture", int? bookingId = null)
        {
            var before = await SnapshotAsync(db);
            using var response = await Void(first, token, target, reason, bookingId);
            Require(response.StatusCode == status && before == await SnapshotAsync(db), $"rejects {name} without changes");
        }
        Task<HttpResponseMessage> Add(HttpClient client, string csrfToken, tblOrder target) =>
            Post(client, csrfToken, "AddMenuItem", target, ("menuItemId", item.IdMenuItem.ToString()), ("quantity", "1"));
    }

    private static Task<tblOrder> Read(KDContext db, tblOrder order) =>
        db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == order.IdOrder);

    private static string PageUrl(tblOrder order) =>
        $"/Admin/Bookings/CurrentOrder?bookingId={order.IdBooking}&orderId={order.IdOrder}";

    private static Task<HttpResponseMessage> Cash(HttpClient client, string token, tblOrder order) =>
        Post(client, token, "SettleOrder", order, ("paymentMethod", "Tiền mặt"), ("amountGiven", "100000"));

    private static Task<HttpResponseMessage> Void(HttpClient client, string token, tblOrder target, string reason, int? bookingId = null) =>
        Post(client, token, "VoidOrder", new tblOrder { IdOrder = target.IdOrder, IdBooking = bookingId ?? target.IdBooking }, ("reason", reason));

    private static async Task<HttpResponseMessage> Post(HttpClient client, string token, string action, tblOrder order,
        params (string Name, string Value)[] extra)
    {
        var fields = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["bookingId"] = order.IdBooking.ToString()!,
            ["orderId"] = order.IdOrder > 0 ? order.IdOrder.ToString() : ""
        };
        foreach (var (name, value) in extra) fields.Add(name, value);
        using var form = new FormUrlEncodedContent(fields);
        return await client.PostAsync("/Admin/Bookings/" + action, form);
    }

    private static async Task<bool> Success(HttpResponseMessage response, string field = "success")
    {
        if (!response.IsSuccessStatusCode) return false;
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.TryGetProperty(field, out var result) && result.GetBoolean();
    }

    private static async Task<(bool Left, bool Right)> Race(Func<Task<HttpResponseMessage>> left, Func<Task<HttpResponseMessage>> right)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Run(Func<Task<HttpResponseMessage>> action)
        {
            await start.Task;
            using var result = await action();
            return await Success(result);
        }
        var a = Run(left);
        var b = Run(right);
        start.SetResult();
        await Task.WhenAll(a, b);
        return (await a, await b);
    }

    private static async Task<string> SnapshotAsync(KDContext db)
    {
        async Task<string> Rows<T>() where T : class => JsonSerializer.Serialize(
            (await db.Set<T>().AsNoTracking().ToListAsync()).Select(row => JsonSerializer.Serialize(db.Entry(row).Properties
                .OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue))).Order());
        return string.Join("|", await Rows<tblBooking>(), await Rows<tblTable>(), await Rows<tblOrder>(),
            await Rows<tblOrder_detail>(), await Rows<tblMomoPayment>(), await Rows<tblPointHistory>(), await Rows<tblMembershipCard>());
    }

    private static void CheckMigration()
    {
        using var db = new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer().Options);
        var migration = new AddOrderVoidAudit();
        var previous = "20261120090000_AddBookingServiceStart";
        var current = "20261120100000_AddOrderVoidAudit";
        var script = db.GetService<IMigrator>().GenerateScript(previous, current);
        Require(!db.Database.HasPendingModelChanges() && migration.UpOperations.Count == 4 &&
            migration.UpOperations.All(op => op is AddColumnOperation { Table: "tblOrder", IsNullable: true, DefaultValue: null }) &&
            migration.DownOperations.Count == 4 && migration.DownOperations.All(op => op is DropColumnOperation { Table: "tblOrder" }) &&
            script.Contains("[VoidReason] nvarchar(500)", StringComparison.Ordinal) &&
            db.Database.GetDbConnection().State == System.Data.ConnectionState.Closed,
            "SQL Server model, migration and rollback checked without opening a connection");
    }

    private static void Require(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException("VOID FAIL: " + name);
        Console.WriteLine("VOID PASS: " + name);
    }

    private sealed class BeforeCommitFailure : DbTransactionInterceptor
    {
        public bool Reached { get; private set; }
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            Reached = true;
            throw new InvalidOperationException("Fixture failure before Void commit.");
        }
    }
}
