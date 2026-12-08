using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;

internal static class SelfCancelPolicyChecks
{
    public static async Task<int> RunAsync(DbContextOptions<KDContext> options, IConfiguration config, Func<Task<int>> seed)
    {
        var count = 0;
        void Check(bool ok, string name) { if (!ok) throw new Exception(name); count++; Console.WriteLine("PASS: policy " + name); }
        MomoSettlementService Settlement(KDContext db) => new(db, new NoNetworkMomo(), new NoPoints());
        async Task<BookingSelfCancelDecision> Decision(int id, bool enabled = true, int? boundary = 1000)
        {
            await using var db = new Fixture(options);
            var booking = await db.tblBooking.Include(b => b.Branch).SingleAsync(b => b.IdBooking == id);
            return await new BookingSelfCancellationService(db, Settlement(db), Options.Create(new BookingWorkflowOptions
                { SelfCancelEnabled = enabled, LegacyBookingHighWatermark = boundary })).EvaluateAsync(booking);
        }
        var id = await seed();
        var staged=new ConfigurationBuilder().AddJsonFile(Path.Combine(Directory.GetCurrentDirectory(),"docs","deployment","BookingSelfCancel.ActivationSettings.json")).Build()
            .GetSection("BookingWorkflow").Get<BookingWorkflowOptions>()!;
        Check(staged.SelfCancelEnabled&&staged.LegacyBookingHighWatermark==4059&&!staged.OutboxWorkerEnabled&&
            !new BookingWorkflowOptions().SelfCancelEnabled, "staged configuration binds 4059 without enabling worker or changing option defaults");
        var off = await Decision(id, false);
        var missing = await Decision(id, boundary: null);
        var legacy = await Decision(id, boundary: id);
        Check(off.Code == "FEATURE_DISABLED" && missing.Code == "CONFIGURATION_UNVERIFIED" && legacy.Code == "LEGACY_UNVERIFIED"
            && new[] { off.Message, missing.Message, legacy.Message }.Distinct().Count() == 3, "distinct feature/configuration/legacy codes and messages");
        Check((await Decision(id)).Allowed, "new unassigned booking needs no confirmation");
        await using (var db = new Fixture(options)) { (await db.tblBooking.FindAsync(id))!.IdTable = 1; await db.SaveChangesAsync(); }
        Check((await Decision(id)).Code == "ASSIGNMENT_UNVERIFIED", "table alone is not confirmation");
        await using (var db = new Fixture(options))
        {
            (await db.tblBooking.FindAsync(id))!.IdTable = null;
            db.BookingConfirmations.Add(new() { BookingId = id, FirstTableId = 1, ConfirmedByUserId = 11, ConfirmedAtUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        Check((await Decision(id)).Code == "CONFIRMED", "confirmation blocks even with current table NULL");
        await using (var db = new Fixture(options)) { (await db.tblBooking.FindAsync(id))!.IdTable=2;await db.SaveChangesAsync(); }
        Check((await Decision(id)).Code == "CONFIRMED", "confirmation remains binding after transfer to a different current table");
        await using (var db = new Fixture(options))
        {
            (await db.BookingConfirmations.FindAsync(id))!.ConfirmedAtUtc = default;
            await db.SaveChangesAsync();
        }
        Check((await Decision(id)).Code == "EVIDENCE_INCONSISTENT", "invalid evidence remains denied");

        // Exercise the real AssignTable controller, failing AFTER persistence but BEFORE its commit.
        var rollback = await seed();
        await using (var db = new Fixture(options)) { db.Add(new tblTable { IdTable=3,IdArea=1,IdStatus=1,TableName="Rollback",isActive=true }); await db.SaveChangesAsync(); }
        await using (var db = new Fixture(options) { FailAssignmentAfterSave = true })
        {
            var controller = new BookingsController(db, NullLogger<BookingsController>.Instance, new NoNotifications(), Settlement(db))
            {
                ControllerContext = new() { HttpContext = new DefaultHttpContext
                { User = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "11"), new(ClaimTypes.Role, "Admin")], "isolated-controller")) } }
            };
            // Same service registrations used by the controller's authorization helper.
            controller.HttpContext.RequestServices = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
                .AddSingleton<IConfiguration>(config).BuildServiceProvider();
            await controller.AssignTable(new() { BookingId = rollback, TableId = 3 }, config);
            Check(db.AssignmentFailureInjected, "actual controller reached SQL SaveChanges before injected failure");
        }
        await using (var db = new Fixture(options))
            Check((await db.tblBooking.FindAsync(rollback))!.IdTable == null &&
                !await db.BookingConfirmations.AnyAsync(c => c.BookingId == rollback) &&
                !await db.BookingEmailOutbox.AnyAsync(e => e.BookingId == rollback), "controller rollback leaves no table/evidence/event in fresh context");
        Check((await Decision(rollback)).Allowed, "rolled-back assignment remains cancellable");
        await using (var db = new Fixture(options))
        {
            var caller = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "20")], "isolated-controller"));
            await new BookingSelfCancellationService(db, Settlement(db), Options.Create(new BookingWorkflowOptions
                { SelfCancelEnabled = true, LegacyBookingHighWatermark = 1000 })).CancelAsync(caller, rollback);
        }
        await using (var db = new Fixture(options)) Check(!(await db.tblBooking.FindAsync(rollback))!.isActive, "cancel after rollback commits in fresh context");
        return count;
    }
}
