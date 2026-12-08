using System.Text.Json;
using KD_Restaurant.Controllers;
using KD_Restaurant.Extensions;
using KD_Restaurant.Migrations;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Logging.Abstractions;

internal static class OrderSnapshotChecks
{
    public static Task MappingAsync()
    {
        // Build SQL Server metadata without opening a connection or starting Program/DbSeeder.
        using var db = new KDContext(new DbContextOptionsBuilder<KDContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=KD_DesignOnly;Integrated Security=True").Options);
        var entity = db.Model.FindEntityType(typeof(tblOrder_detail))!;
        var property = entity.FindProperty(nameof(tblOrder_detail.OriginalPrice))!;
        var migration = new AddOrderOriginalPriceSnapshot();
        if (entity.GetTableName() != "tblOrder_detail" || property.ClrType != typeof(int?) ||
            !property.IsNullable || property.GetColumnType() != "int" ||
            property.GetColumnName(StoreObjectIdentifier.Table("tblOrder_detail", entity.GetSchema())) != "OriginalPrice" ||
            migration.UpOperations.Count != 1 || migration.UpOperations[0] is not AddColumnOperation column ||
            column.Table != "tblOrder_detail" || column.Name != "OriginalPrice" || column.ColumnType != "int" ||
            !column.IsNullable || column.DefaultValue != null || column.DefaultValueSql != null || db.Database.HasPendingModelChanges())
            throw new Exception("Snapshot migration/model mismatch or unexpected data/default operations.");
        var sql = string.Join("\n", db.GetService<IMigrationsSqlGenerator>().Generate(migration.UpOperations).Select(c => c.CommandText));
        if (!sql.Contains("ALTER TABLE [tblOrder_detail] ADD [OriginalPrice] int NULL;", StringComparison.Ordinal))
            throw new Exception("Unexpected SQL Server snapshot migration SQL.");
        return Task.CompletedTask;
    }

    public static async Task RollbackAsync()
    {
        await using var fixture = await Fixture.Create(pending: false);
        await fixture.AddMenuDetail();
        var before = await Snapshot(fixture.Db);
        var failure = new FailDetailSave(await fixture.Db.tblOrder.CountAsync());
        var session = new MemorySession();
        session.SetObjectAsJson("Cart", new List<CartItem>
            { new() { IdMenuItem = 1, Quantity = 2, Price = 80000, OriginalPrice = 100000 } });
        var originalCart = session.GetString("Cart");
        var originalKeys = session.Keys.OrderBy(k => k).ToArray();
        await using (var db = new KDContext(new DbContextOptionsBuilder<KDContext>()
            .UseSqlite(fixture.Connection).AddInterceptors(failure).Options))
        {
            var http = new DefaultHttpContext { Session = session };
            var membership = new MembershipService(db);
            var controller = new CartController(db, Fixture.Gateway(), membership, NullLogger<CartController>.Instance,
                new MomoSettlementService(db, Fixture.Gateway(), membership))
            {
                ControllerContext = new ControllerContext { HttpContext = http }, Url = new TestUrlHelper(),
                TempData = new TempDataDictionary(http, new MemoryTempData())
            };
            try
            {
                await controller.PlaceOrder(1, DateTime.Today.AddDays(1), "17:00", 2,
                    "Snapshot rollback", "Test guest", "0900000001", "rollback@example.invalid");
                throw new Exception("Expected injected detail-save failure.");
            }
            catch (DbUpdateException ex) when (ex.Message == FailDetailSave.Message) { }
        }
        if (!failure.SawPersistedOrder || before != await Snapshot(fixture.Db) ||
            session.GetString("Cart") != originalCart || !session.Keys.OrderBy(k => k).SequenceEqual(originalKeys))
            throw new Exception("Late failure left partial business data or changed cart/access grants.");
    }

    private static async Task<string> Snapshot(KDContext db)
    {
        async Task<string> Rows<T>() where T : class => JsonSerializer.Serialize(
            (await db.Set<T>().AsNoTracking().ToListAsync()).Select(row => JsonSerializer.Serialize(db.Entry(row).Properties
                .OrderBy(p => p.Metadata.Name).ToDictionary(p => p.Metadata.Name, p => p.CurrentValue))).OrderBy(s => s));
        return string.Join("|", await Rows<tblCustomer>(), await Rows<tblBooking>(), await Rows<tblOrder>(),
            await Rows<tblOrder_detail>(), await Rows<tblMomoPayment>(), await Rows<tblMembershipCard>(), await Rows<tblPointHistory>());
    }

    private sealed class FailDetailSave(int originalOrderCount) : SaveChangesInterceptor
    {
        public const string Message = "Snapshot test: injected late detail-save failure.";
        public bool SawPersistedOrder { get; private set; }
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var db = (KDContext)eventData.Context!;
            if (db.ChangeTracker.Entries<tblOrder_detail>().Any(e => e.State == EntityState.Added))
            {
                SawPersistedOrder = await db.tblOrder.CountAsync(cancellationToken) == originalOrderCount + 1;
                throw new DbUpdateException(Message);
            }
            return result;
        }
    }
}
