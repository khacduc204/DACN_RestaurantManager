using KD_Restaurant.Models;

namespace KD_Restaurant.Services;

// Presentation/query categories only. No new persisted status and no automatic mutation.
public static class BookingOperations
{
    public static IOrderedQueryable<tblBooking> Prioritize(IQueryable<tblBooking> query, DateTime now)
    {
        var today = now.Date; var tomorrow = today.AddDays(1); var clock = now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return query.OrderBy(b => b.isActive && b.IdStatus == 1 && b.ServiceStartedAtUtc == null &&
            (b.BookingDate < today || (b.BookingDate < tomorrow && b.TimeSlot != null && b.TimeSlot.IndexOf(":") >= 2 &&
                b.TimeSlot.Length >= b.TimeSlot.IndexOf(":") + 3 && string.Compare(b.TimeSlot.Substring(b.TimeSlot.IndexOf(":") - 2, 5), clock) < 0))
            ? 0 : b.IdStatus == 1 && b.IdTable == null ? 1 : b.IdStatus == 1 ? 2 : b.IdStatus == 2 ? 3 : 4);
    }
    public static readonly IReadOnlyDictionary<string, string> Filters = new Dictionary<string, string>
    {
        ["work"]="Cần xử lý", ["all"]="Tất cả", ["today"]="Hôm nay", ["upcoming"]="Sắp đến", ["waiting"]="Chờ xác nhận",
        ["confirmed"]="Đã phân bàn", ["serving"]="Đang phục vụ", ["overdue"]="Quá hạn / chưa xử lý", ["finished"]="Đã hoàn thành", ["cancelled"]="Đã hủy"
    };
    public static IQueryable<tblBooking> Filter(IQueryable<tblBooking> query, string view, DateTime now)
    {
        var today = now.Date; var tomorrow = today.AddDays(1); var clock = now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var timed = query.Select(b => new { Booking = b, Clock = b.TimeSlot != null && b.TimeSlot.IndexOf(":") >= 2 &&
            b.TimeSlot.Length >= b.TimeSlot.IndexOf(":") + 3 ? b.TimeSlot.Substring(b.TimeSlot.IndexOf(":") - 2, 5) : null });
        return view switch
        {
            "work" => query.Where(b => b.isActive && (b.IdStatus == 1 || b.IdStatus == 2)),
            "today" => query.Where(b => b.BookingDate >= today && b.BookingDate < tomorrow),
            "waiting" => query.Where(b => b.isActive && b.IdStatus == 1 && b.IdTable == null),
            "confirmed" => query.Where(b => b.isActive && b.IdStatus == 1 && b.IdTable != null),
            "serving" => query.Where(b => b.isActive && b.IdStatus == 2),
            "finished" => query.Where(b => !b.isActive && b.IdStatus == 4),
            "cancelled" => query.Where(b => !b.isActive && b.IdStatus == 3),
            "overdue" => timed.Where(x => x.Booking.isActive && x.Booking.IdStatus == 1 && x.Booking.ServiceStartedAtUtc == null &&
                (x.Booking.BookingDate < today || (x.Booking.BookingDate < tomorrow && x.Clock != null && string.Compare(x.Clock, clock) < 0))).Select(x => x.Booking),
            "upcoming" => timed.Where(x => x.Booking.isActive && x.Booking.IdStatus == 1 &&
                (x.Booking.BookingDate >= tomorrow || (x.Booking.BookingDate >= today && x.Clock != null && string.Compare(x.Clock, clock) >= 0))).Select(x => x.Booking),
            _ => query
        };
    }
}
