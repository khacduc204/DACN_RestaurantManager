using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

internal static class IsolatedSqlConcurrency
{
    // No caller-provided connection string. A newly named database on LocalDB only;
    // never connects to the SQLEXPRESS production instance or existing test databases.
    public static async Task RunAsync()
    {
        var database = "KD_PromotionUsage_Isolated_" + Guid.NewGuid().ToString("N");
        Console.WriteLine("Isolated LocalDB fixture target: " + database);
        var builder = new SqlConnectionStringBuilder { DataSource = @"(localdb)\MSSQLLocalDB", InitialCatalog = "master",
            IntegratedSecurity = true, TrustServerCertificate = true, Pooling = false, ConnectTimeout = 15 };
        await using (var master = new SqlConnection(builder.ConnectionString))
        {
            await master.OpenAsync();
            await using var create = master.CreateCommand();
            create.CommandText = $"CREATE DATABASE [{database}]"; // identifier is generated GUID, never request input
            await create.ExecuteNonQueryAsync();
        }
        builder.InitialCatalog = database;
        var options = new DbContextOptionsBuilder<KDContext>().UseSqlServer(builder.ConnectionString).Options;
        int first, second, customerTwo, promotionId;
        await using (var baseline = new BaselineSqlContext(options))
        {
            foreach (var batch in System.Text.RegularExpressions.Regex.Split(baseline.Database.GenerateCreateScript(), @"(?im)^\s*GO\s*$"))
                if (!string.IsNullOrWhiteSpace(batch)) await baseline.Database.ExecuteSqlRawAsync(batch);
        }
        await using (var db = new FixtureSqlContext(options))
        {
            if (!db.Database.GetDbConnection().Database.StartsWith("KD_PromotionUsage_Isolated_", StringComparison.Ordinal)) throw new Exception("Unsafe fixture target");
            // Explicit isolated fixture schema; never EnsureCreated, Migrate or application startup.
            var body = ReviewSql.Body(db);
            try
            {
                await db.Database.ExecuteSqlRawAsync("SET XACT_ABORT ON; BEGIN TRY BEGIN TRANSACTION;\n" + body +
                    "\nTHROW 51090, N'fixture postflight failure', 1; COMMIT; END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK; THROW; END CATCH;");
                throw new Exception("Expected injected postflight failure");
            }
            catch (SqlException ex) when (ex.Number == 51090) { }
            await db.Database.OpenConnectionAsync();
            await using (var command = db.Database.GetDbConnection().CreateCommand())
            {
                command.CommandText = "SELECT CASE WHEN OBJECT_ID(N'dbo.tblPromotionUsage') IS NULL AND COL_LENGTH(N'dbo.tblPromotion',N'MaxUsesPerCustomer') IS NULL THEN 1 ELSE 0 END";
                PromotionCustomerUsageChecks.Check(Convert.ToInt32(await command.ExecuteScalarAsync()) == 1, "SQL postflight failure rolls back both table and column");
            }
            await db.Database.CloseConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("SET XACT_ABORT ON; BEGIN TRY BEGIN TRANSACTION;\n" + body +
                "\nCOMMIT; END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK; THROW; END CATCH;");
            await PromotionCustomerUsageChecks.Fixtures(db);
            var settlement = PromotionCustomerUsageChecks.Settlement(db);
            var promotions = new OrderPromotionService(db, settlement);
            var a = await PromotionCustomerUsageChecks.Order(db);
            var b = await PromotionCustomerUsageChecks.Order(db, branch: 2);
            var c = await PromotionCustomerUsageChecks.Order(db, customer: 2);
            first = a.IdOrder; second = b.IdOrder; customerTwo = c.IdOrder;
            await promotions.ApplyAsync(first, "LIMIT"); await promotions.ApplyAsync(second, "LIMIT"); await promotions.ApplyAsync(customerTwo, "LIMIT");
            promotionId = await db.tblPromotion.Select(p => p.IdPromotion).SingleAsync();
        }
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Attempt(int orderId)
        {
            await gate.Task;
            await using var db = new FixtureSqlContext(options);
            var settlement = PromotionCustomerUsageChecks.Settlement(db);
            try
            {
                await using var tx = await PaymentTransaction.BeginAsync(db);
                await PaymentTransaction.LockOrderAsync(db, orderId);
                var order = await db.tblOrder.Include(o => o.Booking).SingleAsync(o => o.IdOrder == orderId);
                await new PromotionUsageService(db, settlement).ReserveAsync(order);
                await tx.CommitAsync(); return true;
            }
            catch (OrderValueException) { return false; }
            catch (SqlException ex) when (ex.Number == 1205) { return false; } // aborted transaction is not a reserved use
        }
        var requests = new[] { Attempt(first), Attempt(second) }; gate.SetResult();
        var results = await Task.WhenAll(requests);
        PromotionCustomerUsageChecks.Check(results.Count(r => r) == 1, "SQL Server two simultaneous last-use requests: exactly one commits");
        await using (var db = new FixtureSqlContext(options))
        {
            PromotionCustomerUsageChecks.Check(await db.Set<tblPromotionUsage>().CountAsync(u => u.IdPromotion == promotionId && u.IdCustomer == 1 && u.State == PromotionUsageState.Reserved) == 1,
                "SQL actual persisted quota equals one");
        }
        var sameOrder = results[0] ? first : second;
        var repeat = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Attempt(sameOrder)));
        PromotionCustomerUsageChecks.Check(repeat.All(r => r), "SQL repeated same Order is idempotent under contention");
        PromotionCustomerUsageChecks.Check(await Attempt(customerTwo), "SQL independent customer still reserves");
        var more = new List<int>();
        await using (var db = new FixtureSqlContext(options))
        {
            var program = await db.tblPromotion.SingleAsync(); program.MaxUsesPerCustomer = 3; await db.SaveChangesAsync();
            var promotions = new OrderPromotionService(db, PromotionCustomerUsageChecks.Settlement(db));
            for (var i = 0; i < 8; i++)
            {
                var order = await PromotionCustomerUsageChecks.Order(db, branch: i % 2 + 1);
                await promotions.ApplyAsync(order.IdOrder, "LIMIT"); more.Add(order.IdOrder);
            }
        }
        var competing = await Task.WhenAll(more.Select(Attempt));
        PromotionCustomerUsageChecks.Check(competing.Count(r => r) == 2, "SQL eight requests with two remaining uses: exactly two commit");
        await using (var db = new FixtureSqlContext(options))
            PromotionCustomerUsageChecks.Check(await db.Set<tblPromotionUsage>().CountAsync(u => u.IdCustomer == 1 && u.State == PromotionUsageState.Reserved) == 3,
                "SQL persisted use count never exceeds limit three");
        File.WriteAllText("docs/PromotionPerCustomerSqlTestEvidence.json", System.Text.Json.JsonSerializer.Serialize(new {
            CapturedAtUtc = DateTime.UtcNow, Server = @"(localdb)\MSSQLLocalDB", Database = database, ProductionAccess = false,
            DdlBody = "Same migration-generated, dbo-qualified body as review SQL; production target guards not executed on LocalDB",
            InjectedPostflightRollback = "PASS", LastUseConcurrentResults = results, SameOrderEightRequests = repeat,
            EightCompetingResultsWithTwoRemaining = competing, FinalCustomerOneOccupied = 3, SeparateCustomer = "PASS",
            EnsureCreated = false, MigrationsExecuted = false, Seeder = false, FixtureRetained = true
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("PASS: SQL Server concurrent reservation checks on newly created LocalDB fixture " + database + ". Fixture retained; no DROP or production access.");
    }

    private class FixtureSqlContext(DbContextOptions<KDContext> options) : KDContext(options)
    {
        protected override void OnModelCreating(ModelBuilder model)
        {
            base.OnModelCreating(model);
            // Fixed synthetic IDs for fixture principals only. Transaction/locking/indexes
            // of Order, Promotion and Usage use the unmodified SQL Server mappings.
            foreach (var type in new[] { typeof(tblUser), typeof(tblCustomer), typeof(tblRole), typeof(tblBranch), typeof(tblBooking_status) })
                foreach (var property in model.Entity(type).Metadata.FindPrimaryKey()!.Properties)
                {
                    property.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
                    property.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);
                }
        }
    }
    private sealed class BaselineSqlContext(DbContextOptions<KDContext> options) : FixtureSqlContext(options)
    {
        protected override void OnModelCreating(ModelBuilder model)
        {
            base.OnModelCreating(model);
            model.Ignore<tblPromotionUsage>();
            model.Entity<tblPromotion>().Ignore(p => p.MaxUsesPerCustomer);
            model.Entity<tblPromotion>().Metadata.RemoveCheckConstraint("CK_tblPromotion_MaxUsesPerCustomer");
        }
    }
}
