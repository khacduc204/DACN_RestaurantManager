using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Services.Models;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static MembershipLockChecks;
using static MembershipSqlHarness;

internal static class MembershipSqlCases
{
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(25);

    public static async Task<bool> RunAsync(string connectionString, EngineIdentity runtime, RuntimeConnectionGuard connectionGuard)
    {
        await using var seed = OpenContext(connectionString, connectionGuard);
        var status = new tblBooking_status { StatusName = "Reserved", isActive = true };
        var branch = new tblBranch { IsActive = true };
        var role = new tblRole { RoleName = RoleNames.Admin };
        var cashier = new tblUser { UserName = "membership-test-cashier", IsActive = true, Role = role };
        var item = new tblMenuItem { Title = "Test dish", Category = new tblMenuCategory { Title = "Membership test" },
            Price = 100000, IsActive = true, CreatedDate = DateTime.UtcNow, ModifiedDate = DateTime.UtcNow };
        seed.AddRange(status, branch, cashier, item, new tblRolePermission
            { Role = role, PermissionKey = PermissionKeys.BookingManagement, IsAllowed = true });
        await seed.SaveChangesAsync();
        Require(status.IdStatus == 1, "fresh database has the expected Reserved status");
        using var services = new ServiceCollection().AddSingleton<IConfiguration>(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"OrderSettlement:AllowedBranchesByUser:{cashier.IdUser}:0"] = branch.IdBranch.ToString()
            }).Build()).BuildServiceProvider();

        DefaultHttpContext CashierContext() => new()
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, cashier.IdUser.ToString()),
                new Claim(ClaimTypes.Role, RoleNames.Admin)], "membership-fixture"))
        };
        Task Cash(KDContext db, tblOrder order, bool replay = false) => RunCashAsync(db, order, CashierContext(), replay);

        var success = true;
        foreach (var scenario in new[] { "A", "B", "C" })
        foreach (var cashFirst in new[] { true, false })
        {
            var run = $"{scenario}-{(cashFirst ? "cash-first" : "other-first")}";
            try
            {
                var customer = new tblCustomer { FullName = "Membership contention test", IsActive = true };
                var card = new tblMembershipCard { Customer = customer, Points = 100, CardNumber = $"TEST-{run}" };
                tblOrder Order() => new()
                {
                    Booking = new tblBooking { Branch = branch, Customer = customer, IdStatus = status.IdStatus,
                        BookingDate = DateTime.Today, isActive = true },
                    Customer = customer, OriginalAmount = 100000, TotalAmount = 100000, OrderDate = DateTime.Now,
                    tblOrder_detail = { new tblOrder_detail { MenuItem = item, Quantity = 1, OriginalPrice = 100000,
                        PriceSale = 100000, Amount = 100000 } }
                };
                var cash = Order();
                var other = Order();
                seed.AddRange(card, cash, other);
                var callback = scenario == "B" ? SeedPending(seed, other, cashFirst) : null;
                await seed.SaveChangesAsync();

                async Task InvokeOther(KDContext db, bool replay)
                {
                    switch (scenario)
                    {
                        case "A":
                            ExpectAction(await Controller(db, guestOrderId: other.IdOrder)
                                .ConfirmPayment(other.IdOrder, "MOMO", 100), "Success");
                            break;
                        case "B":
                            Require(await Settlement(db).ProcessAsync(callback!), "synthetic callback must settle or replay");
                            break;
                        default:
                            await Cash(db, other, replay);
                            break;
                    }
                }

                Log("case-start", new { run, runtime, engineVersion = runtime.Version, card.IdCard,
                    cashOrder = cash.IdOrder, otherOrder = other.IdOrder });
                DateTime? receiptTime = null;
                await ContendAsync(connectionString, connectionGuard, run, cashFirst, db => Cash(db, cash), db => InvokeOther(db, false),
                    callback == null ? null : async db =>
                    {
                        receiptTime = await AssertReceiptBeforeApplyAsync(db, run, other.IdOrder, callback.TransId);
                    });

                await using var read = OpenContext(connectionString, connectionGuard);
                var originalCashTime = await AssertCashPaidAsync(read, cash.IdOrder, 10);
                var originalOtherTime = await AssertOutcomeAsync(read, scenario, card.IdCard, cash.IdOrder, other.IdOrder, callback?.TransId, receiptTime);
                await using (var replayCash = OpenContext(connectionString, connectionGuard)) await Cash(replayCash, cash, replay: true);
                await using (var replayOther = OpenContext(connectionString, connectionGuard)) await InvokeOther(replayOther, true);
                Require(await AssertCashPaidAsync(read, cash.IdOrder, 10) == originalCashTime &&
                    await AssertOutcomeAsync(read, scenario, card.IdCard, cash.IdOrder, other.IdOrder, callback?.TransId, receiptTime) == originalOtherTime,
                    "replay must preserve both payment times and the exact ledger");
                Log("assertions-pass", new { run, payment = "verified", history = "verified", replay = "verified" });
            }
            catch (Exception ex)
            {
                success = false;
                Log("case-failed", new { run, type = ex.GetType().Name, sqlErrors = SqlErrors(ex) });
            }
        }
        return success;
    }

    private static async Task RunCashAsync(KDContext db, tblOrder order, DefaultHttpContext cashier, bool replay) =>
        ExpectCash(await CashAsync(db, order.IdBooking!.Value, order.IdOrder, cashier), replay);

    private static MomoCallbackModel SeedPending(KDContext db, tblOrder order, bool cashFirst)
    {
        var callback = Fixture.Callback();
        callback.OrderId = cashFirst ? "membership-cash-first" : "membership-momo-first";
        callback.RequestId = callback.OrderId;
        callback.Amount = 50000;
        if (!cashFirst) callback.TransId++;
        callback.Signature = Fixture.Sign(callback);
        order.PointsRedeemed = 50;
        order.RedeemAmount = 50000;
        order.PaymentMethod = "Ví MoMo";
        db.Add(new tblMomoPayment
        {
            Order = order, PartnerCode = "test-partner", MomoOrderId = callback.OrderId!, RequestId = callback.RequestId!,
            OrderInfo = callback.OrderInfo!, Amount = 50000, OrderTotal = 100000, RedeemPoints = 50,
            RedeemAmount = 50000, PaymentMethod = "Ví MoMo", State = MomoPaymentState.Pending
        });
        return callback;
    }

    private static async Task<DateTime?> AssertReceiptBeforeApplyAsync(KDContext read, string run, int orderId, long? transId)
    {
        var receipt = await read.tblMomoPayment.AsNoTracking().SingleAsync(p => p.IdOrder == orderId);
        Require(receipt.State == MomoPaymentState.PaymentReceived && receipt.TransId == transId &&
            receipt.CompletedAt.HasValue &&
            await read.tblOrder.AnyAsync(o => o.IdOrder == orderId && o.PaymentTime == null) &&
            !await read.tblPointHistory.AnyAsync(h => h.ReferenceId == orderId),
            "receipt must be durable before Order payment or point writes");
        Log("assertion-pass", new { run, assertion = "receipt-first" });
        return receipt.CompletedAt;
    }

    private static async Task<DateTime?> AssertOutcomeAsync(KDContext read, string scenario, int cardId,
        int cashOrderId, int otherOrderId, long? transId, DateTime? receiptTime)
    {
        var other = await read.tblOrder.AsNoTracking().SingleAsync(o => o.IdOrder == otherOrderId);
        var receipts = await read.tblMomoPayment.AsNoTracking().Where(p => p.IdOrder == cashOrderId || p.IdOrder == otherOrderId).ToListAsync();
        switch (scenario)
        {
            case "A":
                Require(other.PaymentTime.HasValue && other.PointsRedeemed == 100 && other.PayableAmount == 0 &&
                    other.PointsEarned.GetValueOrDefault() == 0 && receipts.Count == 0,
                    "full points Order must settle without a provider receipt");
                await AssertLedgerAsync(read, cardId, 10, [(cashOrderId, "Earn", 10), (otherOrderId, "Use", 100)]);
                break;
            case "B":
                Require(receipts.Count == 1 && receipts[0] is
                    { State: MomoPaymentState.Succeeded, Amount: 50000, RedeemPoints: 50, CompletedAt: not null } receipt &&
                    receipt.IdOrder == otherOrderId && receipt.TransId == transId && receipt.CompletedAt == receiptTime &&
                    other.PaymentTime == receipt.CompletedAt.Value.ToLocalTime() && other.PointsRedeemed == 50 &&
                    other.PointsEarned == 5 && other.PaymentMethod == "Ví MoMo",
                    "MoMo receipt and Order settlement must match");
                await AssertLedgerAsync(read, cardId, 65, [(cashOrderId, "Earn", 10), (otherOrderId, "Earn", 5), (otherOrderId, "Use", 50)]);
                break;
            default:
                Require(receipts.Count == 0, "cash settlement must not create provider receipts");
                await AssertCashPaidAsync(read, otherOrderId, 10);
                await AssertLedgerAsync(read, cardId, 120, [(cashOrderId, "Earn", 10), (otherOrderId, "Earn", 10)]);
                break;
        }
        return other.PaymentTime;
    }

    private static async Task ContendAsync(string connectionString, RuntimeConnectionGuard connectionGuard, string run, bool cashFirst,
        Func<KDContext, Task> cash, Func<KDContext, Task> other, Func<KDContext, Task>? inspectReceipt)
    {
        var left = new MembershipSqlTrace(run, "cash", holdCard: cashFirst);
        var right = new MembershipSqlTrace(run, "other", holdCard: !cashFirst, pauseFirstCommit: inspectReceipt != null);
        await using var a = OpenContext(connectionString, connectionGuard, left.Commands, left.Transactions);
        await using var b = OpenContext(connectionString, connectionGuard, right.Commands, right.Transactions);
        await using var observer = OpenContext(connectionString, connectionGuard);
        foreach (var db in new[] { a, b, observer }) await db.Database.OpenConnectionAsync();
        left.Spid = ((SqlConnection)a.Database.GetDbConnection()).ServerProcessId;
        right.Spid = ((SqlConnection)b.Database.GetDbConnection()).ServerProcessId;
        var observation = (SqlConnection)observer.Database.GetDbConnection();
        Require(new[] { left.Spid, right.Spid, observation.ServerProcessId }.Distinct().Count() == 3,
            "writer and observer must have different server sessions");
        Log("sessions", new { run, cash = left.Spid, other = right.Spid, observer = observation.ServerProcessId });

        var since = DateTimeOffset.UtcNow;
        Task? cashTask = null;
        Task? otherTask = null;
        var leader = cashFirst ? left : right;
        var follower = cashFirst ? right : left;
        try
        {
            if (inspectReceipt != null)
            {
                otherTask = TrackAsync(other, b, right);
                await ReachAsync(right.ReceiptCommitted.Task, otherTask);
                await inspectReceipt(observer);
            }
            if (cashFirst)
            {
                cashTask = TrackAsync(cash, a, left);
                await ReachAsync(left.CardHeld.Task, cashTask);
                right.ContinueAfterReceipt.TrySetResult();
                otherTask ??= TrackAsync(other, b, right);
            }
            else
            {
                right.ContinueAfterReceipt.TrySetResult();
                otherTask ??= TrackAsync(other, b, right);
                await ReachAsync(right.CardHeld.Task, otherTask);
                cashTask = TrackAsync(cash, a, left);
            }

            await MembershipSqlEvidence.ObserveBlockingAsync(observation, run, leader.Spid, follower.Spid,
                cashFirst ? otherTask : cashTask);
            leader.ReleaseCard.TrySetResult();
            await Task.WhenAll(cashTask, otherTask).WaitAsync(Deadline);
            Require(left.CardHeld.Task.IsCompletedSuccessfully && right.CardHeld.Task.IsCompletedSuccessfully &&
                left.CommitCount == 1 && right.CommitCount == (inspectReceipt == null ? 1 : 2) &&
                !left.HadSqlFailure && !right.HadSqlFailure, "both writers must complete every expected transaction");
            Require(await MembershipSqlEvidence.AssertNoTransactionsAsync(observation, left.Spid, right.Spid),
                "writer sessions must have no open transaction after completion");
        }
        catch
        {
            left.ReleaseCard.TrySetResult();
            right.ReleaseCard.TrySetResult();
            right.ContinueAfterReceipt.TrySetResult();
            var started = new[] { cashTask, otherTask }.OfType<Task>();
            try { await Task.WhenAll(started).WaitAsync(Deadline); }
            catch (Exception ex) { Log("writer-error", new { run, type = ex.GetType().Name, sqlErrors = SqlErrors(ex) }); }
            await MembershipSqlEvidence.ReportDeadlocksAsync(observation, run, left.Spid, right.Spid, since);
            throw;
        }
    }

    private static async Task ReachAsync(Task barrier, Task writer)
    {
        if (await Task.WhenAny(barrier, writer).WaitAsync(Deadline) == writer && !barrier.IsCompletedSuccessfully)
        {
            await writer;
            throw new InvalidOperationException("Writer completed before reaching its expected barrier.");
        }
        await barrier;
    }

    private static async Task TrackAsync(Func<KDContext, Task> writer, KDContext db, MembershipSqlTrace trace)
    {
        try { await writer(db); }
        finally { trace.ReportUncommittedTransactions(); }
    }
}
