using System.Globalization;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Services;

namespace KD_Restaurant.Utilities;

public static class BookingSchedule
{
    public static DateTime VietnamNow => VietnamTime(DateTime.UtcNow);
    public static DateTime VietnamTime(DateTime utc) => DateTime.SpecifyKind(utc.AddHours(7), DateTimeKind.Unspecified);
    public static string RequireFuture(DateTime date, string? value, DateTime? now = null)
    {
        var text = value?.Trim() ?? "";
        if (!TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ||
            time < new TimeOnly(9, 0) || time > new TimeOnly(23, 0) || time.Minute % 30 != 0)
            throw new OrderValueException("Chọn giờ từ 09:00 đến 23:00, phút 00 hoặc 30 (HH:mm). Không tự làm tròn giờ.");
        if (date.Date.Add(time.ToTimeSpan()) < (now ?? VietnamNow))
            throw new OrderValueException("Không thể đặt bàn trong quá khứ.");
        return text;
    }
    public static DateTime? Appointment(DateTime date, string? slot)
    {
        // Legacy ranges are read, never rewritten: their start remains the appointment.
        var match = Regex.Match(slot ?? "", @"(?<!\d)([0-2]\d:[0-5]\d)(?!\d)");
        return match.Success && TimeOnly.TryParseExact(match.Value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? date.Date.Add(time.ToTimeSpan()) : null;
    }
    public const int UsageMinutes = 120;
    public const int EarlyCheckInMinutes = 15;
    public const int LateArrivalMinutes = 15;

    public static (DateTime Start, DateTime End)? Usage(DateTime date, string? slot)
    {
        var stamps = Regex.Matches(slot ?? "", @"(?<!\d)([0-2]\d:[0-5]\d)(?!\d)")
            .Select(m => TimeOnly.TryParseExact(m.Value,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var t) ? (TimeOnly?)t : null).ToArray();
        if(stamps.Length==0 || stamps.Any(t=>t==null))return null;
        var start=date.Date.Add(stamps[0]!.Value.ToTimeSpan());
        var end=stamps.Length>1?date.Date.Add(stamps[1]!.Value.ToTimeSpan()):start.AddMinutes(UsageMinutes);
        if(end<=start)end=end.AddDays(1);
        return(start,end);
    }
    public static bool Intersects(DateTime start,DateTime end,DateTime otherStart,DateTime otherEnd)
        => start<otherEnd && otherStart<end;
    public static bool Overlaps(string? first, string? second)
    {
        var a=Usage(new DateTime(2000,1,1),first);var b=Usage(new DateTime(2000,1,1),second);
        return a==null||b==null||Intersects(a.Value.Start,a.Value.End,b.Value.Start,b.Value.End);
    }

}

public static class BookingTimeSlotProvider
{
    private static readonly IReadOnlyList<string> Slots = Enumerable.Range(0, 29)
        .Select(i => new TimeOnly(9, 0).AddMinutes(i * 30).ToString("HH:mm", CultureInfo.InvariantCulture)).ToArray();
    public static IReadOnlyList<string> GetDefaultSlots() => Slots;
}
