using KD_Restaurant.ViewModels;

namespace KD_Restaurant.Services;

public static class StatisticsDateRange
{
    public static readonly IReadOnlyDictionary<string, string> Options = new Dictionary<string, string>
    {
        ["homnay"] = "Hôm nay", ["homqua"] = "Hôm qua", ["7ngay"] = "7 ngày gần nhất",
        ["30ngay"] = "30 ngày gần nhất", ["thangnay"] = "Tháng này", ["thangtruoc"] = "Tháng trước",
        ["quynay"] = "Quý này", ["quytruoc"] = "Quý trước", ["namnay"] = "Năm nay",
        ["namtruoc"] = "Năm trước", ["custom"] = "Tùy chỉnh"
    };
    public static DateTime VietnamToday() => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,
        TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time")).Date;
    public static StatisticsPeriod Resolve(StatisticsFilter filter, DateTime today)
    {
        today = today.Date;
        var month = new DateTime(today.Year, today.Month, 1);
        var quarter = new DateTime(today.Year, (today.Month - 1) / 3 * 3 + 1, 1);
        var year = new DateTime(today.Year, 1, 1);
        var period = filter.Range switch
        {
            "homnay" => new(today, today.AddDays(1)),
            "homqua" => new StatisticsPeriod(today.AddDays(-1), today),
            "7ngay" => new(today.AddDays(-6), today.AddDays(1)),
            "30ngay" => new(today.AddDays(-29), today.AddDays(1)),
            "thangnay" => new(month, month.AddMonths(1)),
            "thangtruoc" => new(month.AddMonths(-1), month),
            "quynay" => new(quarter, quarter.AddMonths(3)),
            "quytruoc" => new(quarter.AddMonths(-3), quarter),
            "namnay" => new(year, year.AddYears(1)),
            "namtruoc" => new(year.AddYears(-1), year),
            "custom" when filter.StartDate.HasValue && filter.EndDate.HasValue && filter.EndDate.Value.Year < 9999
                => new(filter.StartDate.Value.Date, filter.EndDate.Value.Date.AddDays(1)),
            _ => throw new ArgumentException("Chọn khoảng thời gian hợp lệ và nhập đủ từ ngày, đến ngày.")
        };
        if (period.Start >= period.EndExclusive) throw new ArgumentException("Từ ngày không được sau đến ngày.");
        if (period.Start.Year < 1753 || period.EndExclusive.Year > 9998)
            throw new ArgumentException("Ngày phải nằm trong miền lưu trữ SQL Server (1753–9997).");
        if (filter.Compare && period.Start.AddDays(-period.Days).Year < 1753)
            throw new ArgumentException("Khoảng so sánh nằm ngoài miền ngày SQL Server. Hãy tắt so sánh.");
        return period;
    }
    // PaymentTime/OrderDate/BookingDate are legacy local wall clocks. Request.CreatedAt is UTC.
    public static DateTime ToUtc(DateTime local) => TimeZoneInfo.ConvertTimeToUtc(
        DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time"));
}
