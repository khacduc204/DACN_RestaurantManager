using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

internal static class BookingOrderGuardChecks
{
    private static readonly OrderFinancialEvidence Open = new(OrderFinancialState.Open, false, true, true, []);
    private static readonly OrderFinancialEvidence Paid = new(OrderFinancialState.Paid, true, true, true, [MomoPaymentState.Succeeded]);
    private static readonly OrderFinancialEvidence Voided = new(OrderFinancialState.Voided, false, false, true, []);
    private static readonly DateTimeOffset Started = new(2026, 11, 19, 11, 30, 0, TimeSpan.Zero);
    private static readonly BookingServiceState Serving = new(BookingLifecycle.Serving, Started, null);

    public static Task BookingLifecycleAsync()
    {
        foreach (var (id, active, expected) in new (int?, bool, BookingLifecycle)[]
        {
            (1, true, BookingLifecycle.Reserved), (2, true, BookingLifecycle.Serving),
            (3, false, BookingLifecycle.Cancelled), (4, false, BookingLifecycle.Finished),
            (2, false, BookingLifecycle.Unknown), (4, true, BookingLifecycle.Unknown),
            (null, true, BookingLifecycle.Unknown), (97, true, BookingLifecycle.Unknown)
        })
            Require(BookingOrderGuards.GetBookingLifecycle(new tblBooking { IdStatus = id, isActive = active }) == expected,
                $"Booking mapping for {id}/{active}");

        var reserved = new BookingServiceState(BookingLifecycle.Reserved, null, null);
        Require(!BookingOrderGuards.CanCreateAdditionalOrder(reserved, [], true), "Reserved never creates an additional Order");
        Require(BookingOrderGuards.CanCreateAdditionalOrder(Serving, [Paid, Voided], true), "Serving with handled obligations permits an additional Order");
        Require(Serving.ServiceStartedAtUtc == Started && Serving.ServiceEndedAtUtc == null,
            "eligibility preserves the existing Booking clock");
        var unknownClock = Serving with { ServiceStartedAtUtc = null };
        Require(BookingOrderGuards.CanCreateAdditionalOrder(unknownClock, [], true) &&
            unknownClock.ServiceStartedAtUtc == null, "eligibility does not infer a historical service start");
        Require(!BookingOrderGuards.CanCreateAdditionalOrder(Serving with { ServiceEndedAtUtc = Started.AddHours(1) }, [], true),
            "an already ended Booking cannot create an Order");
        return Task.CompletedTask;
    }

    public static Task OrderReadinessAsync()
    {
        Require(BookingOrderGuards.CanEditOrder(BookingLifecycle.Reserved, Open), "Open Order can be edited while Reserved");
        Require(BookingOrderGuards.CanStartPayment(BookingLifecycle.Serving, Open), "verified Open Order with items can start payment");
        Require(!BookingOrderGuards.CanStartPayment(BookingLifecycle.Serving, Open with { HasItems = false }),
            "empty Draft cannot start payment");
        Require(!BookingOrderGuards.CanEditOrder(BookingLifecycle.Serving, Paid) &&
            !BookingOrderGuards.CanStartPayment(BookingLifecycle.Serving, Paid) &&
            BookingOrderGuards.GetOrderReadiness(Paid) == OrderReadiness.Paid, "Paid cannot be edited or charged again");
        Require(BookingOrderGuards.GetOrderReadiness(Voided) == OrderReadiness.Voided &&
            !BookingOrderGuards.CanEditOrder(BookingLifecycle.Serving, Voided), "voided Order is terminal for edits");

        foreach (var (payment, expected) in new[]
        {
            (MomoPaymentState.Pending, OrderReadiness.Pending),
            (MomoPaymentState.PaymentReceived, OrderReadiness.PaymentReceived),
            (MomoPaymentState.NeedsReview, OrderReadiness.NeedsReview),
            (MomoPaymentState.Succeeded, OrderReadiness.Unknown),
            ((MomoPaymentState)99, OrderReadiness.Unknown)
        })
        {
            var order = Open with { Payments = [MomoPaymentState.Failed, payment] };
            Require(BookingOrderGuards.GetOrderReadiness(order) == expected &&
                !BookingOrderGuards.CanEditOrder(BookingLifecycle.Serving, order) &&
                !BookingOrderGuards.CanStartPayment(BookingLifecycle.Serving, order),
                $"{payment} cannot be treated as a payable or editable Order");
        }

        var failed = Open with { Payments = [MomoPaymentState.Failed] };
        Require(BookingOrderGuards.GetOrderReadiness(failed) == OrderReadiness.Open, "failed request does not discharge the Open Order");
        foreach (var unknown in new[]
        {
            Open with { Payments = null }, Open with { FinancialDataVerified = false },
            Open with { State = OrderFinancialState.Unknown }, Paid with { HasPaymentTime = false },
            Paid with { Payments = [MomoPaymentState.Succeeded, MomoPaymentState.Pending] },
            Voided with { Payments = [MomoPaymentState.PaymentReceived] }
        })
            Require(BookingOrderGuards.GetOrderReadiness(unknown) == OrderReadiness.Unknown,
                "missing or contradictory evidence is Unknown");
        return Task.CompletedTask;
    }

    public static Task ObligationsAsync()
    {
        foreach (var unresolved in new[]
        {
            Open, Open with { HasItems = false }, Open with { Payments = [MomoPaymentState.Failed] },
            Open with { Payments = [MomoPaymentState.Pending] }, Open with { Payments = [MomoPaymentState.PaymentReceived] },
            Open with { Payments = [MomoPaymentState.NeedsReview] }, Open with { State = OrderFinancialState.Unknown }
        })
        {
            Require(BookingOrderGuards.HasOutstandingObligations([Paid, Voided, unresolved], true), "every Order is checked");
            Require(!BookingOrderGuards.CanCreateAdditionalOrder(Serving, [Paid, unresolved], true) &&
                !BookingOrderGuards.CanFinishBooking(Serving, [Paid, unresolved], true),
                "any unresolved Order blocks an additional Order and finish");
        }
        Require(!BookingOrderGuards.CanFinishBooking(Serving, null, true) &&
            !BookingOrderGuards.CanFinishBooking(Serving, [Paid], false) &&
            !BookingOrderGuards.CanCreateAdditionalOrder(Serving, [], false),
            "incomplete Order data or unresolved Booking-level payments block changes");
        Require(BookingOrderGuards.CanFinishBooking(Serving, [Paid, Voided], true) &&
            BookingOrderGuards.CanFinishBooking(Serving, [], true), "Serving can finish with all obligations handled");
        Require(!BookingOrderGuards.CanFinishBooking(Serving with { Lifecycle = BookingLifecycle.Finished }, [], true),
            "Finished cannot transition again");
        return Task.CompletedTask;
    }

    public static async Task SettlementDoesNotCloseAsync()
    {
        await using var fixture = await Fixture.Create();
        var booking = await fixture.Db.tblBooking.SingleAsync();
        var order = await fixture.Db.tblOrder.SingleAsync();
        booking.IdStatus = 2;
        order.TimeIn = Started.UtcDateTime;
        await fixture.Db.SaveChangesAsync();
        var paymentBefore = await fixture.Db.tblMomoPayment.AsNoTracking().SingleAsync();
        Require(paymentBefore.State == MomoPaymentState.Pending, "pending MoMo fixture");

        Require(await fixture.Settlement.ProcessAsync(Fixture.Callback()), "real settlement recorded a signed fixture receipt");
        fixture.Db.ChangeTracker.Clear();
        var after = await fixture.Db.tblBooking.AsNoTracking().SingleAsync();
        var paid = await fixture.Db.tblOrder.AsNoTracking().SingleAsync();
        var receipt = await fixture.Db.tblMomoPayment.AsNoTracking().SingleAsync();
        Require(BookingOrderGuards.GetBookingLifecycle(after) == BookingLifecycle.Serving &&
            paid.TimeIn == Started.UtcDateTime && paid.TimeOut == null && paid.PaymentTime.HasValue &&
            receipt.State == MomoPaymentState.Succeeded, "settling an Order does not finish Booking or rewrite its legacy clock");
    }

    public static async Task BranchAccessAsync()
    {
        await using var fixture = await Fixture.Create();
        var db = fixture.Db;
        db.Add(new tblRole { IdRole = 2, RoleName = RoleNames.Admin });
        db.Add(new tblUser { IdUser = 3, IdRole = 2, UserName = "phase1-employee", IsActive = true });
        var permission = new tblRolePermission { IdRole = 2, PermissionKey = PermissionKeys.BookingManagement, IsAllowed = true };
        db.Add(permission);
        db.Add(new tblBranch { IdBranch = 2, IsActive = true });
        await db.SaveChangesAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BookingTableAssignment:AllowedBranchesByUser:3:0"] = "1",
            ["BookingCancellation:AllowedBranchesByUser:3:0"] = "2"
        }).Build();
        var employee = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "3"),
            new Claim(ClaimTypes.Role, RoleNames.Admin)], "fixture"));
        var assigned = await db.tblBranch.SingleAsync(b => b.IdBranch == 1);
        var other = await db.tblBranch.SingleAsync(b => b.IdBranch == 2);
        Require(await BookingBranchAccess.GetAuthorizedUserIdAsync(db, config, employee, assigned, BookingBranchOperation.AssignTable) == 3 &&
            await BookingBranchAccess.GetAuthorizedUserIdAsync(db, config, employee, assigned, BookingBranchOperation.Cancel) == null &&
            await BookingBranchAccess.GetAuthorizedUserIdAsync(db, config, employee, other, BookingBranchOperation.AssignTable) == null &&
            await BookingBranchAccess.GetAuthorizedUserIdAsync(db, config, employee, other, BookingBranchOperation.Cancel) == 3,
            "both operations keep their existing independent branch grants, including for Admin");
        permission.IsAllowed = false;
        await db.SaveChangesAsync();
        Require(await BookingBranchAccess.GetAuthorizedUserIdAsync(db, config, employee, assigned, BookingBranchOperation.AssignTable) == null,
            "an existing branch assignment cannot bypass a revoked functional permission");
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("BO-02.4 Phase 1: " + description);
    }
}
