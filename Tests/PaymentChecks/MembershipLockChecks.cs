using System.Data.Common;
using System.Text.Json;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

internal static class MembershipLockChecks
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    public static Task CommitThenReadAsync() => OverlapAsync(rollBackFirst: false);
    public static Task RollbackThenReadAsync() => OverlapAsync(rollBackFirst: true);

    private static async Task OverlapAsync(bool rollBackFirst)
    {
        await using var fixture = await Fixture.Create(pending: false);
        fixture.Db.Add(new tblBooking { IdBooking = 2, IdCustomer = 1, IdStatus = 1, isActive = true, BookingDate = DateTime.Today });
        fixture.Db.Add(new tblOrder { IdOrder = 2, IdBooking = 2, IdCustomer = 1, OriginalAmount = 100000, TotalAmount = 100000, OrderDate = DateTime.Now });
        fixture.Db.Add(new tblOrder_detail { IdOrder = 2, IdMenuItem = 1, Quantity = 1, OriginalPrice = 100000, PriceSale = 100000, Amount = 100000 });
        await fixture.Db.SaveChangesAsync();

        var holder = new CommitGate(rollBackFirst);
        var waiter = new BeginProbe();
        await using var first = OpenContext(fixture, holder);
        await using var second = OpenContext(fixture, waiter);
        var a = Controller(first, guestOrderId: 1).ConfirmPayment(1, "MOMO", 100);
        Task<IActionResult>? b = null;
        try
        {
            await holder.Entered.Task.WaitAsync(Deadline);
            // Microsoft.Data.Sqlite can block the calling thread while beginning a transaction.
            b = Task.Run(() => Controller(second, guestOrderId: 2).ConfirmPayment(2, "MOMO", 100));
            await waiter.Entered.Task.WaitAsync(Deadline);
        }
        finally
        {
            holder.Release.TrySetResult();
        }

        ExpectAction(await a.WaitAsync(Deadline), rollBackFirst ? "Checkout" : "Success");
        ExpectAction(await b!.WaitAsync(Deadline), rollBackFirst ? "Success" : "Checkout");
        await AssertStateAsync(fixture.Db, rollBackFirst ? 2 : 1);
    }

    public static async Task RetryAsync()
    {
        await using var fixture = await Fixture.Create(pending: false);
        var failure = new CommitGate(rollBack: true);
        failure.Release.SetResult();
        await using (var db = OpenContext(fixture, failure))
        {
            ExpectAction(await Controller(db).ConfirmPayment(1, "MOMO", 100), "Checkout");
            Require(failure.Entered.Task.IsCompletedSuccessfully, "failure reached the commit boundary");
        }
        await AssertStateAsync(fixture.Db, paidId: null);

        await using (var db = OpenContext(fixture))
            ExpectAction(await Controller(db).ConfirmPayment(1, "MOMO", 100), "Success");
        await AssertStateAsync(fixture.Db, paidId: 1);
        var paidAt = await fixture.Db.tblOrder.Select(o => o.PaymentTime).SingleAsync();

        await using (var db = OpenContext(fixture))
            ExpectAction(await Controller(db).ConfirmPayment(1, "MOMO", 100), "Success");
        await AssertStateAsync(fixture.Db, paidId: 1);
        Require(await fixture.Db.tblOrder.Select(o => o.PaymentTime).SingleAsync() == paidAt, "retry retained payment time");
    }

    public static async Task StaleCardAsync()
    {
        await using var fixture = await Fixture.Create(pending: false);
        await using var db = OpenContext(fixture);
        var tracked = await db.tblMembershipCard.SingleAsync();
        tracked.Points = 0; // An old tracked value must not drive the preview.
        db.Entry(tracked).State = EntityState.Unchanged;
        ExpectAction(await Controller(db).ConfirmPayment(1, "MOMO", 100), "Success");
        await AssertStateAsync(fixture.Db, paidId: 1);
    }

    public static async Task NoRedemptionAsync()
    {
        await using var fixture = await Fixture.Create(pending: false);
        await using var db = OpenContext(fixture);
        ExpectAction(await Controller(db).ConfirmPayment(1, "CASH", 0), "Success");
        await AssertStateAsync(fixture.Db, paidId: null);
        Require(await fixture.Db.tblOrder.Select(o => o.PaymentMethod).SingleAsync() == "Thanh toán tại nhà hàng",
            "payment at the restaurant was selected");
    }

    public static async Task CashReplayAsync()
    {
        await using var fixture = await Fixture.Create(pending: false);
        await fixture.AllowCashierAsync();
        ExpectCash(await CashAsync(fixture.Db, 1), replay: false);
        await AssertLedgerAsync(fixture.Db, 110, (1, "Earn", 10));
        var paidAt = await AssertCashPaidAsync(fixture.Db, 1, 10);
        await using var replay = OpenContext(fixture);
        ExpectCash(await CashAsync(replay, 1), replay: true);
        Require(await AssertCashPaidAsync(fixture.Db, 1, 10) == paidAt, "cash replay retained payment time");
        await AssertLedgerAsync(fixture.Db, 110, (1, "Earn", 10));
    }

    public static async Task CashWithCashAsync()
    {
        await using var fixture = await CashPairAsync();
        await OverlapCashAsync(fixture, async db => ExpectCash(await CashAsync(db, 2), replay: false));
        await AssertCashPaidAsync(fixture.Db, 1, 10);
        await AssertCashPaidAsync(fixture.Db, 2, 10);
        await AssertLedgerAsync(fixture.Db, 120, (1, "Earn", 10), (2, "Earn", 10));
    }

    public static async Task CashWithConfirmAsync()
    {
        await using var fixture = await CashPairAsync();
        await OverlapCashAsync(fixture, async db =>
            ExpectAction(await Controller(db, guestOrderId: 2).ConfirmPayment(2, "MOMO", 100), "Success"));
        await AssertCashPaidAsync(fixture.Db, 1, 10);
        var order = await fixture.Db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == 2);
        Require(order.PaymentTime.HasValue && order.PointsRedeemed == 100 && order.PayableAmount == 0 &&
            order.PointsEarned.GetValueOrDefault() == 0 && !await fixture.Db.tblMomoPayment.AnyAsync(),
            "second order was paid entirely with points");
        await AssertLedgerAsync(fixture.Db, 10, (1, "Earn", 10), (2, "Use", 100));
    }

    public static async Task CashWithMomoAsync()
    {
        await using var fixture = await CashPairAsync();
        var online = await fixture.Db.tblOrder.SingleAsync(o => o.IdOrder == 2);
        online.PointsRedeemed = 50;
        online.RedeemAmount = 50000;
        var payment = new tblMomoPayment
        {
            IdOrder = 2, PartnerCode = "test-partner", RequestId = "request-1", MomoOrderId = "payment-1",
            OrderInfo = "Test order", Amount = 50000, OrderTotal = 100000, RedeemPoints = 50, RedeemAmount = 50000,
            PaymentMethod = "Ví MoMo", State = MomoPaymentState.PaymentReceived, TransId = 123456789,
            ResultCode = 0, CompletedAt = DateTime.UtcNow
        };
        fixture.Db.Add(payment);
        await fixture.Db.SaveChangesAsync();
        await OverlapCashAsync(fixture, async db =>
            Require(await Settlement(db).ReconcileAsync(payment.Id), "durable receipt applied successfully"));
        await AssertCashPaidAsync(fixture.Db, 1, 10);
        online = await fixture.Db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == 2);
        var applied = await fixture.Db.tblMomoPayment.AsNoTracking().SingleAsync();
        Require(online.PaymentTime.HasValue && online.PointsRedeemed == 50 && online.PointsEarned == 5 &&
            applied.State == MomoPaymentState.Succeeded && applied.Id == payment.Id &&
            applied.TransId == payment.TransId && applied.CompletedAt == payment.CompletedAt,
            "MoMo settlement preserved the receipt and applied partial redemption");
        await AssertLedgerAsync(fixture.Db, 65, (1, "Earn", 10), (2, "Earn", 5), (2, "Use", 50));
    }

    public static async Task CashRollbackAsync()
    {
        await using var fixture = await Fixture.Create(pending: false);
        await fixture.AllowCashierAsync();
        var failure = new CommitGate(rollBack: true);
        failure.Release.SetResult();
        await using (var db = OpenContext(fixture, failure))
            Require(await CashAsync(db, 1) is ObjectResult { StatusCode: 503 }, "injected failure returns 503");
        Require(failure.Entered.Task.IsCompletedSuccessfully, "failure reached the commit boundary");
        var order = await fixture.Db.tblOrder.AsNoTracking().SingleAsync();
        Require(order.PaymentTime == null && order.TotalCost == null && order.PointsEarned.GetValueOrDefault() == 0,
            "cash settlement fields rolled back");
        await AssertLedgerAsync(fixture.Db, 100);
        await using (var retry = OpenContext(fixture))
            ExpectCash(await CashAsync(retry, 1), replay: false);
        await using (var replay = OpenContext(fixture))
            ExpectCash(await CashAsync(replay, 1), replay: true);
        await AssertCashPaidAsync(fixture.Db, 1, 10);
        await AssertLedgerAsync(fixture.Db, 110, (1, "Earn", 10));
    }

    public static async Task CashWithoutMembershipAsync()
    {
        await using var fixture = await CashPairAsync();
        fixture.Db.Remove(await fixture.Db.tblMembershipCard.SingleAsync());
        var guest = await fixture.Db.tblBooking.SingleAsync(b => b.IdBooking == 2);
        guest.IdCustomer = null;
        await fixture.Db.SaveChangesAsync();
        await using (var db = OpenContext(fixture))
        {
            ExpectCash(await CashAsync(db, 1), replay: false);
            Require(await CashAsync(db, 2) is ConflictObjectResult, "mismatched Order and Booking customer rejected");
        }
        await AssertCashPaidAsync(fixture.Db, 1, 0);
        var order = await fixture.Db.tblOrder.SingleAsync(o => o.IdOrder == 2);
        Require(order.PaymentTime == null && order.TotalCost == null, "mismatched order was left unpaid");
        order.IdCustomer = null;
        await fixture.Db.SaveChangesAsync();
        await using (var db = OpenContext(fixture))
            ExpectCash(await CashAsync(db, 2), replay: false);
        await AssertCashPaidAsync(fixture.Db, 2, 0);
        Require(!await fixture.Db.tblPointHistory.AnyAsync() && !await fixture.Db.tblMembershipCard.AnyAsync(),
            "neither a guest nor a customer without a card produced history or a card");
    }

    private static async Task<Fixture> CashPairAsync()
    {
        var fixture = await Fixture.Create(pending: false);
        try
        {
            await fixture.AllowCashierAsync();
            fixture.Db.Add(new tblBooking { IdBooking = 2, IdBranch = 1, IdCustomer = 1, IdStatus = 1, isActive = true, BookingDate = DateTime.Today });
            fixture.Db.Add(new tblOrder { IdOrder = 2, IdBooking = 2, IdCustomer = 1, OriginalAmount = 100000, TotalAmount = 100000, OrderDate = DateTime.Now });
            fixture.Db.Add(new tblOrder_detail { IdOrder = 2, IdMenuItem = 1, Quantity = 1, OriginalPrice = 100000, PriceSale = 100000, Amount = 100000 });
            await fixture.Db.SaveChangesAsync();
            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }

    private static async Task OverlapCashAsync(Fixture fixture, Func<KDContext, Task> next)
    {
        var holder = new CommitGate(rollBack: false);
        var waiter = new BeginProbe();
        await using var first = OpenContext(fixture, holder);
        await using var second = OpenContext(fixture, waiter);
        var cash = CashAsync(first, 1);
        Task? other = null;
        try
        {
            await holder.Entered.Task.WaitAsync(Deadline);
            other = Task.Run(() => next(second));
            await waiter.Entered.Task.WaitAsync(Deadline);
        }
        finally
        {
            holder.Release.TrySetResult();
        }
        ExpectCash(await cash.WaitAsync(Deadline), replay: false);
        await other!.WaitAsync(Deadline);
    }

    internal static MomoSettlementService Settlement(KDContext db) => new(db, Fixture.Gateway(), new MembershipService(db));

    private static Task<IActionResult> CashAsync(KDContext db, int id) => CashAsync(db, id, id, Fixture.CashierContext(3));

    internal static Task<IActionResult> CashAsync(KDContext db, int bookingId, int orderId, DefaultHttpContext cashier) =>
        new BookingsController(db, NullLogger<BookingsController>.Instance, new NoNotifications(), Settlement(db))
        {
            ControllerContext = new ControllerContext { HttpContext = cashier },
            Url = new TestUrlHelper()
        }.SettleOrder(new() { BookingId = bookingId, OrderId = orderId, PaymentMethod = "Tiền mặt", AmountGiven = 100000 });

    internal static void ExpectCash(IActionResult result, bool replay)
    {
        Require(result is JsonResult, $"expected cash settlement success, got {result.GetType().Name}");
        var json = JsonSerializer.SerializeToElement(((JsonResult)result).Value);
        Require(json.GetProperty("success").GetBoolean() && json.GetProperty("alreadyPaid").GetBoolean() == replay,
            "cash settlement returned the expected replay state");
    }

    internal static async Task<DateTime?> AssertCashPaidAsync(KDContext db, int id, int earned)
    {
        var order = await db.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == id);
        Require(order.PaymentTime.HasValue && order.PaymentMethod == "Tiền mặt" && order.TotalCost == 100000 &&
            order.PointsEarned.GetValueOrDefault() == earned && order.PointsRedeemed.GetValueOrDefault() == 0,
            $"cash order {id} stored payment and Earn");
        return order.PaymentTime;
    }

    private static async Task AssertLedgerAsync(KDContext db, int balance, params (int Order, string Kind, int Points)[] expected)
    {
        var cardId = await db.tblMembershipCard.Select(c => c.IdCard).SingleAsync();
        await AssertLedgerAsync(db, cardId, balance, expected, allHistory: true);
    }

    internal static async Task AssertLedgerAsync(KDContext db, int cardId, int balance,
        (int Order, string Kind, int Points)[] expected, bool allHistory = false)
    {
        var orderIds = expected.Select(h => h.Order).Distinct().ToArray();
        var card = await db.tblMembershipCard.AsNoTracking().SingleAsync(c => c.IdCard == cardId);
        var history = await db.tblPointHistory.AsNoTracking()
            .Where(h => allHistory || h.IdCard == cardId || (h.ReferenceId.HasValue && orderIds.Contains(h.ReferenceId.Value)))
            .OrderBy(h => h.ReferenceId).ThenBy(h => h.ChangeType).ToListAsync();
        Require(card.Points == balance, "persisted shared card balance");
        Require(history.All(h => h.IdCard == cardId && h.ReferenceId.HasValue) &&
            history.Select(h => (h.ReferenceId.GetValueOrDefault(), h.ChangeType, h.Points))
                .SequenceEqual(expected.OrderBy(h => h.Order).ThenBy(h => h.Kind, StringComparer.Ordinal)),
            "persisted Earn/Use history by order");
    }

    private static KDContext OpenContext(Fixture fixture, params IInterceptor[] interceptors)
    {
        var connection = new SqliteConnectionStringBuilder(fixture.Connection.ConnectionString) { DefaultTimeout = 5 };
        return new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlite(connection.ConnectionString)
            .AddInterceptors(interceptors).Options);
    }

    internal static CartController Controller(KDContext db, int? guestOrderId = null, IMomoPaymentService? testGateway = null)
    {
        var http = new DefaultHttpContext { Session = new MemorySession() };
        if (guestOrderId.HasValue) OrderAccess.GrantCreatedOrder(http.Session, guestOrderId.Value);
        else http.User = Fixture.User(1);
        var gateway = testGateway ?? Fixture.Gateway();
        var membership = new MembershipService(db);
        return new CartController(db, gateway, membership, NullLogger<CartController>.Instance,
            new MomoSettlementService(db, gateway, membership))
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            Url = new TestUrlHelper(),
            TempData = new TempDataDictionary(http, new MemoryTempData())
        };
    }

    private static async Task AssertStateAsync(KDContext db, int? paidId)
    {
        var card = await db.tblMembershipCard.AsNoTracking().SingleAsync();
        var orders = await db.tblOrder.AsNoTracking().ToListAsync();
        var history = await db.tblPointHistory.AsNoTracking().ToListAsync();
        Require(card.Points == (paidId.HasValue ? 0 : 100), "persisted card balance");
        foreach (var order in orders)
        {
            var paid = order.IdOrder == paidId;
            Require(order.PaymentTime.HasValue == paid && order.PointsRedeemed.GetValueOrDefault() == (paid ? 100 : 0) &&
                order.RedeemAmount.GetValueOrDefault() == (paid ? 100000 : 0) &&
                order.PointsEarned.GetValueOrDefault() == 0 && order.TotalAmount == 100000, $"persisted order {order.IdOrder}");
        }
        Require(paidId.HasValue
            ? history.Count == 1 && history[0].ChangeType == "Use" && history[0].ReferenceId == paidId &&
                history[0].IdCard == card.IdCard && history[0].Points == 100
            : history.Count == 0, "persisted point history");
        Require(!await db.tblMomoPayment.AnyAsync(), "no provider transaction for full redemption or cash");
    }

    internal static void ExpectAction(IActionResult result, string action) =>
        Require(result is RedirectToActionResult redirect && redirect.ActionName == action,
            $"expected {action}, got {(result as RedirectToActionResult)?.ActionName ?? result.GetType().Name}");

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class CommitGate(bool rollBack) : DbTransactionInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(Deadline);
            if (rollBack) throw new InvalidOperationException("Injected failure before payment commit.");
            return result;
        }
    }

    private sealed class BeginProbe : DbTransactionInterceptor
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }
}
