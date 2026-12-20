using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;

internal static class CostSnapshotChecks
{
    public static async Task<int> RunAsync()
    {
        var checks = 0;
        void Check(bool ok, string name) { if (!ok) throw new Exception("Cost snapshot: " + name); checks++; }
        await using var db = new KDContext(new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var date = new DateTime(2026, 11, 29);
        db.AddRange(new tblBranch { IdBranch = 1, BranchName = "Memory branch" },
            new tblBooking { IdBooking = 1, IdBranch = 1, BookingDate = date, isActive = false, IdStatus = 4, ServiceEndedAtUtc = date.AddHours(5) },
            new tblMenuItem { IdMenuItem = 1, Title = "Known cost", PriceCost = 40000 },
            new tblMenuItem { IdMenuItem = 2, Title = "Unknown legacy cost", PriceCost = -1 });
        await db.SaveChangesAsync();
        tblOrder Add(int id, int menu, int quantity, bool paid = true)
        {
            var order = new tblOrder { IdOrder = id, IdBooking = 1, OrderDate = date, Status = 1,
                TotalAmount = quantity * 100000, OriginalAmount = quantity * 100000,
                PaymentMethod = "Tiền mặt", PaymentTime = paid ? date.AddHours(12) : null, TotalCost = paid ? quantity * 100000 : null };
            order.tblOrder_detail.Add(new tblOrder_detail { Id = id, IdOrder = id, IdMenuItem = menu, Quantity = quantity,
                PriceSale = 100000, OriginalPrice = 100000, Amount = quantity * 100000,
                UnitCostSnapshot = 9999999, CostSnapshotAtUtc = DateTime.MinValue });
            db.Add(order); return order;
        }
        Add(1, 1, 2); Add(2, 2, 1); Add(3, 1, 1, false);
        await db.SaveChangesAsync();
        var first = await db.tblOrder_detail.SingleAsync(d => d.Id == 1);
        var legacy = await db.tblOrder_detail.SingleAsync(d => d.Id == 2);
        var snapshotTime = first.CostSnapshotAtUtc;
        Check(first.UnitCostSnapshot == 40000 && snapshotTime?.Kind == DateTimeKind.Utc, "server cost/UTC overwrite request values");
        Check(legacy.UnitCostSnapshot == null && legacy.CostSnapshotAtUtc == null, "invalid source is unknown, never zero");
        var service = new RestaurantStatisticsService(db); var period = new StatisticsPeriod(date,date.AddDays(1));
        var totals = await service.TotalsAsync(db.tblBranch,period,default);
        Check(totals.Revenue == 300000 && totals.KnownCost == 80000 && totals.CostedLines == 1 && totals.DetailLines == 2, "only paid lines enter COGS");
        Check(totals.Cogs == null && totals.GrossProfit == null && totals.GrossMargin == null, "incomplete period never shows full profit as confirmed");
        Check(totals.CompleteCostOrders == 1 && totals.CostCoveredRevenue == 200000 && totals.ConfirmedGrossProfit == 120000, "confirmed subset separated from missing-cost revenue");
        var rows = await service.OrderRows(RestaurantStatisticsService.InPeriod(service.Paid(db.tblBranch),period)).ToListAsync();
        Check(rows.Single(r=>r.Id==1).Cogs == 80000 && rows.Single(r=>r.Id==1).GrossProfit == 120000 && rows.Single(r=>r.Id==1).GrossMargin == 60, "order COGS/profit/margin");
        Check(rows.Single(r=>r.Id==2).GrossProfit == null, "legacy NULL never filled from catalog");
        var menu1 = await db.tblMenuItem.FindAsync(1); menu1!.PriceCost = 90000;
        var menu2 = await db.tblMenuItem.FindAsync(2); menu2!.PriceCost = 70000;
        await db.SaveChangesAsync();
        Check(first.UnitCostSnapshot == 40000 && legacy.UnitCostSnapshot == null, "menu cost changes do not reprice/backfill lines");
        first.Quantity = 3; first.Amount = 300000;
        var header = await db.tblOrder.FindAsync(1); header!.TotalAmount = 300000; header.OriginalAmount = 300000; header.TotalCost = 300000;
        await db.SaveChangesAsync();
        Check(first.UnitCostSnapshot == 40000 && first.CostSnapshotAtUtc == snapshotTime, "quantity update preserves unit snapshot/time");
        Add(4,1,1); db.SaveChanges();
        Check((await db.tblOrder_detail.SingleAsync(d=>d.Id==4)).UnitCostSnapshot == 90000, "new line captures new cost; synchronous SaveChanges also covered");
        var costTotals = await service.TotalsAsync(db.tblBranch,period,default);
        Check(costTotals.KnownCost == 210000 && costTotals.Revenue == 500000, "quantity/new line aggregates use per-line cost");
        first.UnitCostSnapshot = 1;
        var denied = false; try { await db.SaveChangesAsync(); } catch(InvalidOperationException) { denied = true; }
        Check(denied,"persisted snapshot edits rejected");
        db.ChangeTracker.Clear();
        var empty = await service.TotalsAsync(db.tblBranch,new(date.AddDays(2),date.AddDays(3)),default);
        Check(empty.PaidOrders == 0 && empty.GrossMargin == null, "empty data no divide by zero");
        var mixedChart = await service.ChartAsync(RestaurantStatisticsService.InPeriod(service.Paid(db.tblBranch),period),period,default);
        Check(mixedChart[12].Cogs == null && mixedChart[12].GrossProfit == null,"chart bucket with unknown cost stays null");
        return checks;
    }
}
