using System.Globalization;
using System.ComponentModel.DataAnnotations;

namespace KD_Restaurant.ViewModels;

public sealed class StatisticsFilter
{
    public string Range { get; set; } = "homnay";
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public int? BranchId { get; set; }
    public bool Compare { get; set; }
    public string Table { get; set; } = "orders";
    public string Sort { get; set; } = "date_desc";
    [StringLength(200)] public string? Search { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 25;
}

public sealed record StatisticsPeriod(DateTime Start, DateTime EndExclusive)
{
    public int Days => (EndExclusive - Start).Days;
    public StatisticsPeriod Previous => new(Start.AddDays(-Days), Start);
    public string Label => $"{Start:dd/MM/yyyy} – {EndExclusive.AddDays(-1):dd/MM/yyyy}";
}

public sealed class StatisticsTotals
{
    public decimal DeliveryFee { get; set; }
    public int PaidOrders { get; set; }
    public decimal Revenue { get; set; }
    public decimal Goods { get; set; }
    public decimal Original { get; set; }
    public decimal Promotion { get; set; }
    public decimal Redeemed { get; set; }
    public decimal Payable { get; set; }
    public long PointsUsed { get; set; }
    public long PointsEarned { get; set; }
    public int PromotionOrders { get; set; }
    public int BenefitCustomers { get; set; }
    public int Customers { get; set; }
    public int ReturningCustomers { get; set; }
    public int Bookings { get; set; }
    public int MissingSnapshots { get; set; }
    public int MismatchedCash { get; set; }
    public int DetailLines { get; set; }
    public int CostedLines { get; set; }
    public decimal KnownCost { get; set; }
    public int CompleteCostOrders { get; set; }
    public decimal CostCoveredRevenue { get; set; }
    public decimal CompleteCost { get; set; }
    public decimal? Cogs => PaidOrders == 0 || CompleteCostOrders == PaidOrders ? KnownCost : null;
    public decimal? GrossProfit => Cogs.HasValue ? Revenue - Cogs.Value : null;
    public decimal? GrossMargin => Revenue > 0 && GrossProfit.HasValue ? GrossProfit.Value / Revenue * 100 : null;
    public decimal? ConfirmedGrossProfit => CompleteCostOrders > 0 ? CostCoveredRevenue - CompleteCost : null;
    public int MissingCostLines => DetailLines - CostedLines;
    public decimal? CostCoverage => DetailLines > 0 ? CostedLines * 100m / DetailLines : null;
    public decimal Average => PaidOrders == 0 ? 0 : Revenue / PaidOrders;
}

public sealed record StatisticsMetric(string Name, decimal? Value, decimal? Previous, string Formula, bool Money, bool Percent = false)
{
    public decimal? ChangePercent => Value.HasValue && Previous is > 0 ? (Value - Previous.Value) / Previous.Value * 100 : null;
    public decimal? Difference => Previous.HasValue ? Value - Previous.Value : null;
}
public sealed class StatisticsRow
{
    public string Label { get; set; } = "";
    public int Id { get; set; }
    public int? BookingId { get; set; }
    public int BranchId { get; set; }
    public DateTime? Date { get; set; }
    public int Count { get; set; }
    public long Quantity { get; set; }
    public decimal Amount { get; set; }
    public decimal Goods { get; set; }
    public decimal Promotion { get; set; }
    public decimal Redeemed { get; set; }
    public int Bookings { get; set; }
    public int DetailLines { get; set; }
    public int CostedLines { get; set; }
    public decimal KnownCost { get; set; }
    public bool RevenueAllocated { get; set; } = true;
    public int IncompleteCostOrders { get; set; }
    public bool CostComplete => RevenueAllocated && IncompleteCostOrders == 0 && DetailLines > 0 && DetailLines == CostedLines;
    public decimal? Cogs => CostComplete || (Count == 0 && DetailLines == 0) ? KnownCost : null;
    public decimal? GrossProfit => Cogs.HasValue && RevenueAllocated ? Amount - Cogs : null;
    public decimal? GrossMargin => Amount > 0 && GrossProfit.HasValue ? GrossProfit / Amount * 100 : null;
}
public sealed class StatisticsChartPoint
{
    public string Label { get; set; } = "";
    public decimal Revenue { get; set; }
    public int Orders { get; set; }
    public decimal? Cogs { get; set; }
    public decimal? GrossProfit { get; set; }
}
public sealed class RestaurantStatisticsViewModel
{
    public StatisticsFilter Filter { get; set; } = new();
    public StatisticsPeriod? Period { get; set; }
    public string? Error { get; set; }
    public List<StatisticsRow> Branches { get; set; } = new();
    public StatisticsTotals Totals { get; set; } = new();
    public StatisticsTotals? Previous { get; set; }
    public List<StatisticsMetric> Metrics { get; set; } = new();
    public List<StatisticsChartPoint> Chart { get; set; } = new();
    public List<StatisticsRow> TopQuantity { get; set; } = new();
    public List<StatisticsRow> TopRevenue { get; set; } = new();
    public List<StatisticsRow> BranchStats { get; set; } = new();
    public List<StatisticsRow> PaymentStats { get; set; } = new();
    public List<StatisticsRow> OrderStates { get; set; } = new();
    public List<StatisticsRow> BookingStates { get; set; } = new();
    public List<StatisticsRow> MomoStates { get; set; } = new();
    public List<StatisticsRow> Rows { get; set; } = new();
    public int RowCount { get; set; }
    public int ExcludedOrders { get; set; }
    public bool CanExport { get; set; }
    public DateTime GeneratedAtUtc { get; set; }
    public List<StatisticsRow> PromotionStats { get; set; } = new();
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(RowCount / (decimal)Filter.PageSize));
    public static string Money(decimal value) => value.ToString("N0", CultureInfo.GetCultureInfo("vi-VN")) + " ₫";
}
