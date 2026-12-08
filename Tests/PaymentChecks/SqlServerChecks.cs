using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static class SqlServerChecks
{
    public static async Task RunAsync(string instance, bool seeder = false, bool checkIn = false, bool menuItem = false, bool menu = false, bool slider = false, bool money = false, bool orderState = false, bool consistency = false, bool identity = false)
    {
        if (!Regex.IsMatch(instance, "^KD_PaymentChecks_[a-f0-9]{8}$"))
            throw new InvalidOperationException("Only a disposable test LocalDB instance is permitted.");
        var root = Path.GetFullPath("Tests/PaymentChecks/.artifacts");
        Directory.CreateDirectory(root);
        var name = instance + "_Test";
        var mdf = Path.GetFullPath(Path.Combine(root, name + ".mdf"));
        var ldf = Path.GetFullPath(Path.Combine(root, name + "_log.ldf"));
        if (!mdf.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            !ldf.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe file location.");
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = $"(localdb)\\{instance}", InitialCatalog = "master", IntegratedSecurity = true,
            TrustServerCertificate = true, ConnectTimeout = 15
        };
        await using var master = new SqlConnection(builder.ConnectionString);
        await master.OpenAsync();
        var created = false;
        try
        {
            await using (var command = master.CreateCommand())
            {
                command.CommandText = $"CREATE DATABASE [{name}] ON PRIMARY (NAME=N'{name}', FILENAME=N'{mdf.Replace("'", "''")}') LOG ON (NAME=N'{name}_log', FILENAME=N'{ldf.Replace("'", "''")}')";
                await command.ExecuteNonQueryAsync();
                created = true;
            }
            builder.InitialCatalog = name;
            DbContextOptions<KDContext> Options() => new DbContextOptionsBuilder<KDContext>().UseSqlServer(builder.ConnectionString).Options;
            await using var db = new KDContext(Options());
            // Actual model/constraints, no migration and no production configuration.
            await db.Database.EnsureCreatedAsync();
            if (identity || consistency || orderState || checkIn || money)
            {
                var role = new tblRole { RoleName = "Admin" };
                db.AddRange(new tblBranch { IsActive = true }, new tblUser { UserName = "fixture-cashier", IsActive = true, Role = role },
                    new tblRolePermission { Role = role, PermissionKey = KD_Restaurant.Utilities.PermissionKeys.BookingManagement, IsAllowed = true });
                await db.SaveChangesAsync();
            }
            if (identity)
            {
                await OrderIdentityChecks.RunSqlAsync(Options());
                return;
            }
            if (consistency)
            {
                await MoneyConsistencyChecks.RunSqlAsync(Options());
                return;
            }
            if (orderState)
            {
                await OrderStateChecks.RunSqlAsync(Options());
                return;
            }
            if (money)
            {
                await MoneyChecks.RunSqlAsync(Options());
                return;
            }
            if (slider)
            {
                await SliderChecks.RunSqlAsync(Options());
                return;
            }
            if (menu)
            {
                await MenuChecks.RunSqlAsync(Options());
                return;
            }
            if (menuItem)
            {
                await MenuItemChecks.RunSqlAsync(Options());
                return;
            }
            if (checkIn)
            {
                await CurrentOrderChecks.RunSqlAsync(Options());
                return;
            }
            if (seeder)
            {
                await SeederChecks.RunAsync(Options());
                return;
            }
            Console.WriteLine("SQL PASS 1: actual EF model creates in a new disposable database");
            var customer = new tblCustomer { FullName = "SQL test", IsActive = true };
            var booking = new tblBooking { Customer = customer, BookingDate = DateTime.Today, isActive = true };
            var order = new tblOrder { Customer = customer, Booking = booking, OriginalAmount = 100000, TotalAmount = 100000, OrderDate = DateTime.Now };
            var category = new tblMenuCategory { Title = "SQL money fixture" };
            var item = new tblMenuItem { Category = category, Title = "SQL dish", Price = 100000, IsActive = true };
            db.Add(new tblOrder_detail { Order = order, MenuItem = item, Quantity = 1, OriginalPrice = 100000, PriceSale = 100000, Amount = 100000 });
            var card = new tblMembershipCard { Customer = customer, CardNumber = "SQL-TEST", Points = 100 };
            var payment = new tblMomoPayment { Order = order, PartnerCode = "test-partner", MomoOrderId = "payment-1", RequestId = "request-1",
                OrderInfo = "Test order", Amount = 100000, OrderTotal = 100000, PaymentMethod = "Ví MoMo" };
            db.AddRange(order, card, payment); await db.SaveChangesAsync();

            async Task<bool> Send(MomoCallbackModel callback)
            {
                for (var retry = 0; retry < 5; retry++)
                {
                    await using var independent = new KDContext(Options());
                    try { return await new MomoSettlementService(independent, Fixture.Gateway(), new MembershipService(independent)).ProcessAsync(callback); }
                    catch (Exception ex) when (IsTransientSql(ex))
                    {
                        // EF may wrap 1205 in DbUpdateException and InvalidOperationException.
                        // MomoNotify returns 503 for this; simulate the gateway sending the IPN again.
                        Console.WriteLine("SQL RETRY: lock conflict rolled back; replaying the callback in a fresh context.");
                        await Task.Delay(50);
                    }
                }
                throw new Exception("SQL retry budget exhausted.");
            }
            async Task Together(MomoCallbackModel first, MomoCallbackModel second)
            {
                var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var tasks = new[] { Task.Run(async () => { await start.Task; return await Send(first); }),
                    Task.Run(async () => { await start.Task; return await Send(second); }) };
                start.SetResult();
                if (!(await Task.WhenAll(tasks)).All(x => x)) throw new Exception("Concurrent callback was not accepted.");
            }
            await Together(Fixture.Callback(), Fixture.Callback());
            db.ChangeTracker.Clear();
            if (await db.tblPointHistory.CountAsync() != 1 || (await db.tblMembershipCard.SingleAsync()).Points != 110)
                throw new Exception("SQL callback concurrency duplicated point writes.");
            Console.WriteLine("SQL PASS 2: simultaneous callbacks settle once with SQL Server locks");
            var paidAt = (await db.tblOrder.SingleAsync()).PaymentTime;
            await Send(Fixture.Callback());
            db.ChangeTracker.Clear();
            if ((await db.tblOrder.SingleAsync()).PaymentTime != paidAt) throw new Exception("Repeated callback changed timestamp.");
            Console.WriteLine("SQL PASS 3: callback replay preserves PaymentTime");

            var callbacks = new List<MomoCallbackModel>();
            for (var i = 2; i <= 3; i++)
            {
                var another = new tblOrder { IdCustomer = customer.IdCustomer, IdBooking = booking.IdBooking, OriginalAmount = 100000, TotalAmount = 100000,
                    RedeemAmount = 80000, PointsRedeemed = 80, OrderDate = DateTime.Now };
                db.tblMomoPayment.Add(new tblMomoPayment { Order = another, PartnerCode = "test-partner", RequestId = $"request-{i}",
                    MomoOrderId = $"payment-{i}", OrderInfo = "Test order", Amount = 20000, OrderTotal = 100000,
                    RedeemPoints = 80, RedeemAmount = 80000, PaymentMethod = "Ví MoMo" });
                db.Add(new tblOrder_detail { Order = another, IdMenuItem = item.IdMenuItem, Quantity = 1, OriginalPrice = 100000, PriceSale = 100000, Amount = 100000 });
                var callback = Fixture.Callback(); callback.OrderId = $"payment-{i}"; callback.RequestId = $"request-{i}";
                callback.Amount = 20000; callback.TransId = 123456789 + i; callback.Signature = Fixture.Sign(callback); callbacks.Add(callback);
            }
            await db.SaveChangesAsync();
            await Together(callbacks[0], callbacks[1]);
            db.ChangeTracker.Clear();
            if ((await db.tblMembershipCard.SingleAsync()).Points != 32 ||
                await db.tblMomoPayment.CountAsync(p => p.State == MomoPaymentState.NeedsReview) != 1 ||
                await db.tblMomoPayment.CountAsync(p => p.TransId != null) != 3)
                throw new Exception("SQL shared-card concurrency lost a receipt or corrupted points.");
            Console.WriteLine("SQL PASS 4: shared-card concurrency preserves balance and both captured receipts");
        }
        finally
        {
            if (created)
            {
                SqlConnection.ClearAllPools();
                await using var cleanup = master.CreateCommand();
                cleanup.CommandText = $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}];";
                await cleanup.ExecuteNonQueryAsync();
                Console.WriteLine("Disposable SQL database removed.");
            }
        }
    }

    private static bool IsTransientSql(Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
            if (current is SqlException sql && sql.Number is 1205 or 1222) return true;
        return false;
    }
}
