using System.Security.Claims;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

if(args.SequenceEqual(new[]{"--admin-runtime-readonly"})||args.SequenceEqual(new[]{"--admin-controller-readonly"}))
{
    // Narrow runtime regression for the reported timeout. SELECT only, no login/payment writes.
    var runtimeConfig=new ConfigurationBuilder().SetBasePath(Directory.GetCurrentDirectory()).AddJsonFile("appsettings.BranchAccess.json").Build();
    await using var runtimeDb=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer(@"Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;MultipleActiveResultSets=False;ApplicationIntent=ReadOnly").AddInterceptors(new SelectOnlyInterceptor()).Options);
    if(await runtimeDb.Database.SqlQueryRaw<string>("SELECT DB_NAME() AS [Value]").SingleAsync()!="KD_Restaurant"||
        await runtimeDb.Database.SqlQueryRaw<string>("SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) AS [Value]").SingleAsync()!=@"KHACDUC204\SQLEXPRESS")throw new Exception("Wrong runtime check target");
    var runtimeAccess=new AccessControl(runtimeDb,runtimeConfig);
    var runtimeCaller=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"11"),new(ClaimTypes.Role,"Admin")],"read-only controller verification"));
    if(!await runtimeAccess.RouteAsync(runtimeCaller,"Home","Index"))throw new Exception("Existing Admin access not verified");
    var runtimeScope=await runtimeAccess.BranchesAsync(runtimeCaller);var runtimeService=new RestaurantStatisticsService(runtimeDb);
    var runtimeToday=StatisticsDateRange.VietnamToday();
    foreach(var runtimePeriod in args[0]=="--admin-controller-readonly"?Array.Empty<StatisticsPeriod>():new[]{new StatisticsPeriod(runtimeToday,runtimeToday.AddDays(1)),new StatisticsPeriod(new DateTime(2026,1,1),new DateTime(2027,1,1))})
    {
        var runtimeWatch=System.Diagnostics.Stopwatch.StartNew();
        var runtimeReport=await runtimeService.BuildAsync(runtimeScope,new StatisticsFilter(),runtimePeriod,default);
        var runtimePaid=await RestaurantStatisticsService.InPeriod(runtimeService.Paid(runtimeScope),runtimePeriod).ToListAsync();
        foreach(var runtimeRow in runtimeReport.BranchStats)
        {
            var subset=runtimePaid.Where(p=>p.BranchId==runtimeRow.Id).ToArray();
            if(runtimeRow.Amount!=subset.Sum(p=>p.Revenue)||runtimeRow.Count!=subset.Length||runtimeRow.Goods!=subset.Sum(p=>p.Goods)||
                runtimeRow.Promotion!=subset.Sum(p=>p.Promotion)||runtimeRow.Redeemed!=subset.Sum(p=>p.Redeemed)||runtimeRow.KnownCost!=subset.Sum(p=>p.KnownCost)||
                runtimeRow.DetailLines!=subset.Sum(p=>p.DetailLines)||runtimeRow.CostedLines!=subset.Sum(p=>p.CostedLines)||runtimeRow.IncompleteCostOrders!=subset.Count(p=>p.DetailLines==0||p.DetailLines!=p.CostedLines))throw new Exception("Branch aggregates changed financial evidence");
        }
        if(runtimeReport.BranchStats.Sum(r=>r.Amount)!=runtimeReport.Totals.Revenue||runtimeReport.BranchStats.Sum(r=>r.Count)!=runtimeReport.Totals.PaidOrders)throw new Exception("Dashboard totals differ");
        Console.WriteLine($"PASS: live SQL report days={runtimePeriod.Days}, elapsed={runtimeWatch.Elapsed.TotalSeconds:F2}s; verified branch revenue/count/discount/cost unchanged; no timeout increase.");
    }
    var runtimeCollection=new ServiceCollection().AddSingleton(runtimeAccess).AddLogging();
    runtimeCollection.AddControllersWithViews();
    using var runtimeServices=runtimeCollection.BuildServiceProvider();
    var runtimeController=new HomeController(runtimeDb){ControllerContext=new(){HttpContext=new DefaultHttpContext{User=runtimeCaller,RequestServices=runtimeServices}}};
    var runtimeAction=await runtimeController.Index(new StatisticsFilter());
    if(runtimeAction is not ViewResult{Model:RestaurantStatisticsViewModel{Error:null}})throw new Exception("Live Dashboard controller did not return data");
    var runtimeVnpay=new VnpayTransactionsController(runtimeDb,runtimeAccess,null!,null!,
        Microsoft.Extensions.Options.Options.Create(new KD_Restaurant.Options.VnpayOptions{Enabled=true,Environment="Sandbox"}),
        Microsoft.Extensions.Options.Options.Create(new KD_Restaurant.Options.PaymentLedgerOptions{Enabled=true}))
        {ControllerContext=new(){HttpContext=new DefaultHttpContext{User=runtimeCaller,RequestServices=runtimeServices}}};
    if(await runtimeVnpay.Index(null,null,null,null) is not ViewResult{Model:VnpayAdminList})throw new Exception("Live VNPAY list controller did not return data");
    var deniedCaller=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"15"),new(ClaimTypes.Role,"Staff")],"read-only verification"));
    runtimeController.ControllerContext.HttpContext.User=deniedCaller;
    if(await runtimeController.Index(new StatisticsFilter{BranchId=2}) is not ForbidResult)throw new Exception("Branch scope guard changed");
    Console.WriteLine("PASS: real Dashboard and VNPAY list controllers return ViewModels; existing branch denial preserved. No authentication cookie issued, no browser login claimed.");
    await StatisticsHttpChecks.RunAsync(runtimeDb,runtimeConfig,runtimeReadOnly:true);
    return;
}

if (args.SequenceEqual(new[] { "--sql-hourly-smoke" }))
{
    // SELECT-only regression for SQL Server error 9810; no application startup or schema writes.
    await using var sql = new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer(
        "Server=KHACDUC204\\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;ApplicationIntent=ReadOnly").Options);
    await sql.Database.OpenConnectionAsync();
    await using (var identity = sql.Database.GetDbConnection().CreateCommand())
    {
        identity.CommandText = "SELECT CASE WHEN CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))=N'KHACDUC204\\SQLEXPRESS' AND DB_NAME()=N'KD_Restaurant' AND DATABASEPROPERTYEX(DB_NAME(),'Status')=N'ONLINE' THEN 1 ELSE 0 END";
        if (Convert.ToInt32(await identity.ExecuteScalarAsync()) != 1) throw new Exception("Wrong SQL target");
    }
    var today = StatisticsDateRange.VietnamToday();
    var day = new StatisticsPeriod(today, today.AddDays(1));
    var statistics = new RestaurantStatisticsService(sql);
    foreach (var branchId in new int?[] { null, 1, 2 })
    {
        var branches = branchId.HasValue ? sql.tblBranch.Where(b => b.IdBranch == branchId) : sql.tblBranch;
        var paid = statistics.Paid(branches).Where(p => p.Date >= day.Start && p.Date < day.EndExclusive);
        var hourlyChart = await statistics.ChartAsync(paid, day, default);
        if (hourlyChart.Count != 24 || hourlyChart.Sum(p => p.Orders) != await paid.CountAsync() ||
            hourlyChart.Sum(p => p.Revenue) != await paid.SumAsync(p => p.Revenue)) throw new Exception("Hourly totals mismatch");
        var hourlyReport = await statistics.BuildAsync(branches, new StatisticsFilter { Compare = true }, day, default);
        if (hourlyReport.Chart.Count != 24 || hourlyReport.Totals.Revenue != hourlyChart.Sum(p => p.Revenue)) throw new Exception("Report totals mismatch");
        Console.WriteLine($"PASS: SQL hourly chart + full report + previous period, branch {branchId?.ToString() ?? "all"}; 24 buckets match recorded totals.");
    }
    return;
}
var checks = 0;
void Check(bool ok, string label) { if (!ok) throw new Exception("FAIL: " + label); checks++; }
void Reject(Action action, string label) { try { action(); } catch (ArgumentException) { checks++; return; } throw new Exception(label); }
var now = new DateTime(2026, 11, 25);
var period = StatisticsDateRange.Resolve(new(), now);
Check(period.Start == now && period.EndExclusive == now.AddDays(1), "today half-open");
foreach (var option in StatisticsDateRange.Options.Keys.Where(x => x != "custom"))
    Check(StatisticsDateRange.Resolve(new() { Range = option }, now).Days > 0, option);
var custom = new StatisticsFilter { Range = "custom", StartDate = now.AddDays(-2), EndDate = now, Compare = true };
var threeDays = StatisticsDateRange.Resolve(custom, now);
Check(threeDays.Days == 3 && threeDays.Previous.EndExclusive == threeDays.Start && threeDays.Previous.Days == 3, "custom and previous period");
Reject(() => StatisticsDateRange.Resolve(new() { Range = "custom", StartDate = now, EndDate = now.AddDays(-1) }, now), "inverted date rejected");
Check(StatisticsDateRange.ToUtc(now) == now.AddHours(-7), "UTC boundary for MoMo requests");
Check(new StatisticsMetric("x", 10, 0, "", false).ChangePercent == null, "zero comparison not infinite");
Check(new StatisticsMetric("x", 20, 10, "", false).ChangePercent == 100, "comparison percent");
Check(HomeController.Csv("=SUM(A1)").StartsWith("\"'="), "CSV formula escaped");
Check(HomeController.Csv("a\"b") == "\"a\"\"b\"", "CSV quotes escaped");

if (args.Contains("--sql-readonly"))
{
    // Opt-in SELECT-only production validation. No application entrypoint or schema initialization.
    var configuration = new ConfigurationBuilder().SetBasePath(Directory.GetCurrentDirectory()).AddJsonFile("appsettings.json").AddJsonFile("appsettings.BranchAccess.json").Build();
    var connection = configuration.GetConnectionString("DefaultConnection")!;
    var target = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connection);
    Check(target.DataSource.Equals(@"KHACDUC204\SQLEXPRESS", StringComparison.OrdinalIgnoreCase) && target.InitialCatalog == "KD_Restaurant", "approved SELECT target");
    await using var sql = new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer(connection)
        .AddInterceptors(new SelectOnlyInterceptor()).Options);
    var server = await sql.Database.SqlQueryRaw<string>("SELECT CAST(SERVERPROPERTY('ServerName') AS nvarchar(128)) AS [Value]").SingleAsync();
    var database = await sql.Database.SqlQueryRaw<string>("SELECT DB_NAME() AS [Value]").SingleAsync();
    Check(server.Equals(@"KHACDUC204\SQLEXPRESS", StringComparison.OrdinalIgnoreCase) && database == "KD_Restaurant", "live SQL identity");
    Console.WriteLine("SELECT target confirmed: " + server + " / " + database);
    var sqlOffset = await sql.Database.SqlQueryRaw<int>("SELECT DATEPART(TZOFFSET, SYSDATETIMEOFFSET()) AS [Value]").SingleAsync();
    Check(sqlOffset == 420 && TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes == 420, "SQL and application host UTC+7 for legacy local clocks");
    var existingIndexes = await sql.Database.SqlQueryRaw<string>("SELECT OBJECT_NAME(i.object_id) + ':' + i.name AS [Value] FROM sys.indexes i WHERE i.name IS NOT NULL AND OBJECT_NAME(i.object_id) IN ('tblOrder','tblOrder_detail','tblMomoPayment','tblOrderPromotion','tblBooking','tblUserBranch')").ToListAsync();
    Console.WriteLine("Existing indexes (read only): " + string.Join(", ", existingIndexes));
    var realAccess = new AccessControl(sql, configuration);
    foreach (var (id, role, expected) in new[] { (11,"Admin",new[] {1,2}), (14,"Manager",new[] {1,2}), (15,"Staff",new[] {1}), (17,"Staff",new[] {2}) })
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)], "SELECT-check"));
        Check((await (await realAccess.BranchesAsync(principal)).Select(b => b.IdBranch).OrderBy(x => x).ToListAsync()).SequenceEqual(expected), "live read-only branch scope " + id);
    }
    var service = new RestaurantStatisticsService(sql);
    foreach (var p in new[] { period, threeDays, new StatisticsPeriod(new(2026, 1, 1), new(2027, 1, 1)), new StatisticsPeriod(new(2024, 1, 1), new(2027, 1, 1)) })
    {
        var sqlReport = await service.BuildAsync(sql.tblBranch, new() { Compare = p.Days <= 3 }, p, default);
        Check(sqlReport.Totals.Revenue >= 0 && sqlReport.Chart.Count > 0, "real SQL aggregates/buckets " + p.Days);
        Console.WriteLine($"SQL read-only report {p.Label}: {sqlReport.Totals.PaidOrders} paid orders; {sqlReport.Chart.Count} buckets.");
    }
    foreach (var table in new[] { "orders", "daily", "items", "branches", "payments" })
        foreach (var sort in new[] { "amount_desc", "profit_desc", "margin_desc" })
            Check(await service.DetailQuery(sql.tblBranch.Where(b => b.IdBranch == 1), new(new(2026, 1, 1), new(2027, 1, 1)), new() { Table = table, Sort = sort }).Take(2).ToListAsync() != null, "SQL detail " + table + "/" + sort);
    Console.WriteLine($"PASS: {checks} checks including SELECT-only SQL Server.");
    return;
}

// Isolated EF InMemory data only. Never EnsureCreated, Migrate, Seeder or SQL writes.
await using var db = new KDContext(new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("Statistics-" + Guid.NewGuid()).Options);
var config = new ConfigurationManager(); config["Security:SuperAdminUserIds:0"] = "11";
foreach (var role in new[] { (1, "Admin"), (2, "Manager"), (3, "Staff"), (4, "Customer") })
    db.Add(new tblRole { IdRole = role.Item1, RoleName = role.Item2 });
foreach (var user in new[] { (11, 1), (12, 1), (14, 2), (15, 3), (17, 3), (20, 4) })
    db.Add(new tblUser { IdUser = user.Item1, IdRole = user.Item2, UserName = "fixture" + user.Item1, IsActive = true });
foreach (var id in new[] { 1, 2, 3 }) db.Add(new tblBranch { IdBranch = id, BranchName = "Branch" + id, IsActive = true });
foreach (var pair in new[] { (14, 1), (14, 2), (15, 1), (17, 2) }) db.Add(new tblUserBranch { IdUser = pair.Item1, IdBranch = pair.Item2 });
foreach (var role in new[] { 1, 2, 3 }) db.Add(new tblRolePermission { IdRole = role, PermissionKey = PermissionKeys.Dashboard, IsAllowed = true });
db.Add(new tblCustomer { IdCustomer = 1, IsActive = true });
db.Add(new tblMenuItem { IdMenuItem = 1, Title = "Món test", Price = 999999, PriceCost = 999999 });
void Finished(int id, DateTime end) => db.Add(new tblBooking { IdBooking=id, IdBranch=1, IdCustomer=1,
    BookingDate=id==1 ? now : now.AddDays(-1), IdStatus=4, isActive=false, ServiceEndedAtUtc=end.AddHours(-7) });
Finished(1,now);
Finished(3,now.AddDays(1).AddTicks(-1));
Finished(4,now.AddDays(1));
Finished(5,now.AddDays(-1));
db.Add(new tblBooking { IdBooking = 2, IdBranch = 2, IdCustomer = 1, BookingDate = now, IdStatus = 2, isActive = true });
await db.SaveChangesAsync(); // Catalog must exist when the server captures new detail costs.
tblOrder AddOrder(int id, int booking = 1, DateTime? date = null, bool paid = true)
{
    var o = new tblOrder { IdOrder = id, IdBooking = booking, IdCustomer = 1, OrderDate = date ?? now, PaymentTime = paid ? date ?? now : null,
        Status = 1, TotalAmount = 100000, OriginalAmount = 120000, TotalCost = 100000, PaymentMethod = "Tiền mặt", PointsRedeemed = 0, RedeemAmount = 0 };
    db.Add(o); db.Add(new tblOrder_detail { Id = id, IdOrder = id, IdMenuItem = 1, Quantity = 2, PriceSale = 50000, OriginalPrice = 60000, Amount = 100000 });
    return o;
}
AddOrder(1); // included at exact start
AddOrder(2, booking: 3, date: now.AddDays(1).AddTicks(-1)); // included before exclusive end
AddOrder(3, booking: 4, date: now.AddDays(1)); // excluded at end
AddOrder(4, paid: false).TotalCost = null;
var momo = AddOrder(5); momo.PaymentMethod = "MoMo"; momo.TotalCost = null; momo.RedeemAmount = 10000; momo.PointsRedeemed = 10;
db.Add(new tblOrderPromotion { IdOrder = 5, IdPromotion = 1, IdBranchSnapshot = 1, DiscountAmount = 20000, ConfirmedAtUtc = now, RowVersion = [1] });
tblMomoPayment Receipt(long id, int order, MomoPaymentState state, long trans) => new() { Id = id, IdOrder = order, State = state, TransId = trans,
    Amount = 70000, PaymentMethod = "MoMo", PartnerCode = "test", RequestId = "req" + id, MomoOrderId = "m" + id,
    ResultCode = 0, CompletedAt = now, CreatedAt = now, OrderTotal = 100000, RedeemAmount = 10000, RedeemPoints = 10 };
db.Add(Receipt(1, 5, MomoPaymentState.Succeeded, 123)); db.Add(Receipt(2, 5, MomoPaymentState.Succeeded, 123)); // same receipt, defensive duplicate
var pending = AddOrder(6); pending.PaymentMethod = "MoMo"; db.Add(Receipt(3, 6, MomoPaymentState.Pending, 0));
var failed = AddOrder(7); failed.PaymentMethod = "MoMo"; db.Add(Receipt(4, 7, MomoPaymentState.Failed, 0));
AddOrder(8).VoidedAtUtc = now;
AddOrder(9, 2);
AddOrder(10).IsPristineDraft = true;
var ambiguous = AddOrder(11); ambiguous.PaymentMethod = "MoMo"; ambiguous.TotalCost = null;
db.Add(Receipt(5, 11, MomoPaymentState.Succeeded, 125)); db.Add(Receipt(6, 11, MomoPaymentState.Succeeded, 126));
AddOrder(12, booking: 5, date: now.AddDays(-1));
await db.SaveChangesAsync(); db.ChangeTracker.Clear();
var svc = new RestaurantStatisticsService(db);
var branch1 = db.tblBranch.Where(b => b.IdBranch == 1);
var paidRows = await RestaurantStatisticsService.InPeriod(svc.Paid(branch1), period).ToListAsync();
Check(paidRows.Count == 3 && paidRows.Sum(x => x.Revenue) == 270000, "cash, momo, duplicate callback, pending, failed, void, unpaid, boundaries");
Check(paidRows.Single(x => x.Id == 5).Revenue == 70000, "promotion and redemption never added to revenue/deducted twice");
var totals = await svc.TotalsAsync(branch1, period, default);
Check(totals.Promotion == 20000 && totals.Redeemed == 10000 && totals.PointsUsed == 10, "promotion/points aggregates");
Check(paidRows.Single(x => x.Id == 5).KnownCost == 1999998 &&
    (await svc.OrderRows(svc.Paid(branch1)).SingleAsync(x => x.Id == 5)).GrossProfit == 70000 - 1999998,
    "cost and profit use recorded revenue after promotion/points exactly once");
Check(totals.Bookings == 1 && totals.PaidOrders == 3, "one Booking multiple Order no multiplication");
Check(totals.ReturningCustomers == 1 && (await svc.TotalsAsync(branch1, period.Previous, default)).Revenue == 100000, "returning customer and equal previous-period aggregate");
var items = await svc.Items(RestaurantStatisticsService.InPeriod(svc.Paid(branch1), period)).ToListAsync();
Check(items.Single().Goods == 300000 && items.Single().Amount == 270000 && items.Single().Quantity == 6, "item revenue allocated from recorded receipts; goods snapshot ignores current catalog price");
var chart = await svc.ChartAsync(RestaurantStatisticsService.InPeriod(svc.Paid(branch1), period), period, default);
Check(chart.Count == 24 && chart[1].Revenue == 0 && chart.Sum(x => x.Revenue) == 270000, "hour buckets zero fill");
var access = new AccessControl(db, config);
ClaimsPrincipal Caller(int id, string role) => new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, id.ToString()), new(ClaimTypes.Role, role)], "test"));
foreach (var (id, role, count) in new[] { (11, "Admin", 3), (12, "Admin", 0), (14, "Manager", 2), (15, "Staff", 1), (17, "Staff", 1), (20, "Customer", 0) })
{
    var caller = Caller(id, role); var scope = await access.BranchesAsync(caller);
    Check(await scope.CountAsync() == count, "branch scope " + id);
    Check(await access.RouteAsync(caller, "Home", "Index") == (count > 0 && role != "Customer"), "dashboard gate " + id);
    Check(await access.RouteAsync(caller, "Home", "Export") == (id == 11), "export explicit permission " + id);
}
var provider = new ServiceCollection().AddSingleton(access).AddLogging().BuildServiceProvider();
HomeController Controller(ClaimsPrincipal user) => new(db) { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = user, RequestServices = provider } } };
Check(await Controller(Caller(15, "Staff")).Index(new() { BranchId = 2 }) is ForbidResult, "direct URL cross branch");
Check(await Controller(Caller(20, "Customer")).Index(new()) is ForbidResult, "Customer controller denial");
Check(await Controller(Caller(15, "Staff")).Export(new() { BranchId = 2 }) is ForbidResult, "GET/POST export denial");
var filter = new StatisticsFilter { Range = "custom", StartDate = now, EndDate = now, BranchId = 1, Page = 999, PageSize = 10, Sort = "amount_desc", Table = "orders" };
var report = await svc.BuildAsync(branch1, filter, period, default);
Check(filter.Page == 1 && report.Rows.Sum(x => x.Amount) == totals.Revenue, "pagination uses same period and financial formula");
Check(await svc.DetailQuery(branch1, period, filter).CountAsync() == 3, "export same dataset across pages");
checks += await StatisticsHttpChecks.RunAsync(db, config);
db.tblUserBranch.Single(a => a.IdUser == 15 && a.IdBranch == 1).IsActive = false; await db.SaveChangesAsync();
Check(!await access.RouteAsync(Caller(15, "Staff"), "Home", "Index"), "old principal assignment revocation fails closed");
db.tblUser.Single(u => u.IdUser == 14).IsActive = false; await db.SaveChangesAsync();
Check(!await access.RouteAsync(Caller(14, "Manager"), "Home", "Index"), "locked account denied");

// Generate SQL with SQL Server provider, without opening a connection.
await using var translation = new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer("Server=statistics.invalid;Database=NeverConnect;Integrated Security=True").Options);
var sqlService = new RestaurantStatisticsService(translation,new OfflinePaymentSchema());
foreach (var table in new[] { "orders", "daily", "items", "branches", "payments" })
    foreach (var sort in new[] { "date_desc", "amount_desc", "amount_asc", "quantity_desc", "profit_desc", "margin_desc", "name" })
        Check(sqlService.DetailQuery(translation.tblBranch.Where(b => b.IdBranch == 1), period, new() { Table = table, Sort = sort }).Take(25).ToQueryString().Contains("SELECT"), "SQL translation " + table + "/" + sort);
checks += await CostSnapshotChecks.RunAsync();
Console.WriteLine($"PASS: {checks} statistics checks (InMemory fixtures + SQL translation; no production writes or schema initialization).");

sealed class OfflinePaymentSchema : IStatisticsPaymentSchema
{
    public bool HasLedger(KDContext db)=>false;
    public bool HasDemoTenders(KDContext db)=>false;
}

sealed class SelectOnlyInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
{
    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
        System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
        Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (!command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Non-SELECT command rejected");
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }
}
