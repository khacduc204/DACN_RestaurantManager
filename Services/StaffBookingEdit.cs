using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

// Admin pages do not run the customer culture middleware. Localize only the edit controls.
public static class StaffEditText
{
    private static readonly System.Resources.ResourceManager Resources =
        new("KD_Restaurant.Resources.SharedResources", typeof(SharedResources).Assembly);
    public static string Get(HttpContext http, string key) => Resources.GetString(key,
        System.Globalization.CultureInfo.GetCultureInfo(
            http.Request.Cookies[Localization.CustomerLanguage.CookieName] == "en-US" ? "en-US" : "vi-VN")) ?? key;
}

internal static class StaffBookingEdit
{
    internal static string Version(tblBooking b) =>
        $"{CustomerBookingEdit.Version(b)}.{b.IdStatus}.{b.IdTable}.{b.ServiceStartedAtUtc?.Ticks}";

    // The caller has already limited this query to the employee's readable branches.
    internal static async Task<HashSet<int>> EligibleAsync(KDContext db, IQueryable<tblBooking> scope)
    {
        var candidates = await scope.AsNoTracking().Where(b => b.CheckoutCompleted && b.isActive &&
            b.IdBranch != null && b.Branch.IsActive && b.ServiceEndedAtUtc == null && b.FinishedByUserId == null &&
            ((b.IdStatus == 1 && b.ServiceStartedAtUtc == null) ||
             (b.IdStatus == 2 && b.ServiceStartedAtUtc != null && b.IdTable != null)) &&
            (b.PrePayment ?? 0) == 0 &&
            !db.BookingCancellations.Any(x => x.BookingId == b.IdBooking) &&
            !db.BookingRefundRequests.Any(x => x.BookingId == b.IdBooking) &&
            !db.Set<BookingRefundObligation>().Any(x => x.BookingId == b.IdBooking))
            .Select(b => new { b.IdBooking, b.IdStatus }).ToDictionaryAsync(b => b.IdBooking, b => b.IdStatus);
        var ids = candidates.Keys.ToArray();
        if (ids.Length == 0) return [];
        var orders = await db.tblOrder.AsNoTracking().Where(o => o.IdBooking.HasValue && ids.Contains(o.IdBooking.Value)).ToListAsync();
        var allowed = ids.ToHashSet();
        if (orders.Count == 0) return allowed;
        // Even a partial capture, a reserved promotion or an unresolved payment prevents a schedule change.
        var orderIds = orders.Select(o => o.IdOrder).ToArray();
        var evidence = db.OrderPayments.Select(p => p.IdOrder)
            .Concat(db.VnpayPayments.Select(p => p.IdOrder))
            .Concat(db.VnpayRefunds.Select(p => p.IdOrder))
            .Concat(db.tblMomoPayment.Select(p => p.IdOrder))
            .Concat(db.tblPromotionUsage.Select(p => p.IdOrder))
            .Concat(db.tblOrderPromotion.Select(p => p.IdOrder))
            .Concat(db.tblPointHistory.Where(h => h.ReferenceId.HasValue).Select(h => h.ReferenceId!.Value));
        if (await TenderStore.AvailableAsync(db))
            evidence = evidence.Concat(db.PaymentTenders.Select(p => p.IdOrder));
        var blocked = await evidence.Where(id => orderIds.Contains(id)).ToHashSetAsync();
        foreach (var o in orders)
        {
            var id = o.IdBooking!.Value;
            if (blocked.Contains(o.IdOrder) || o.OrderType != OrderType.DineIn || o.Status != 1 || o.HasVoidMarker ||
                o.TimeOut != null || (candidates[id] == 1 && o.TimeIn != null) || o.PaymentTime != null ||
                o.TotalCost != null || o.DeliveryFeeAmount != 0 || (o.RedeemAmount ?? 0) != 0 ||
                (o.PointsRedeemed ?? 0) != 0 || (o.PointsEarned ?? 0) != 0 ||
                o.PaymentMethod is not (null or "" or "Chưa xác định" or "Thanh toán tại nhà hàng" or "Chuyển khoản ngân hàng"))
                allowed.Remove(id);
        }
        return allowed;
    }

    internal static async Task<string?> ApplyAsync(KDContext db, tblBooking booking, CustomerBookingEditInput input)
    {
        if (db.Database.CurrentTransaction == null) throw new InvalidOperationException();
        if (input.Guests is not (>= 1 and <= 100) || input.Note?.Length > 255) return "Reservation.EditInvalid";
        var serving = booking.IdStatus == 2;
        var date = booking.BookingDate;
        var slot = booking.TimeSlot;
        if (serving)
        {
            if (input.Date != null || input.Slot != null) return "StaffEdit.Fixed";
        }
        else
        {
            if (!DateTime.TryParseExact(input.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out date) || date == DateTime.MaxValue.Date)
                return "Reservation.EditInvalid";
            try { slot = BookingSchedule.RequireFuture(date, input.Slot); }
            catch (OrderValueException) { return "Reservation.EditTime"; }
        }
        if (booking.IdTable is int table)
        {
            await PaymentTransaction.LockTableAsync(db, table);
            if (!await db.tblTables.AnyAsync(t => t.IdTable == table && t.Type != null && t.Type.isActive &&
                    t.Type.MaxSeats >= input.Guests) ||
                !await TableAvailability.AvailableAsync(db, table, date, slot, booking.IdBooking,
                    branchId: booking.IdBranch, guests: input.Guests))
                return "StaffEdit.Table";
        }
        else
        {
            try { await BookingCheckoutWriter.RequireAvailabilityAsync(db, booking.IdBranch!.Value, date, slot!, input.Guests.Value, booking.IdBooking); }
            catch (OrderValueException) { return "Reservation.EditUnavailable"; }
        }
        if (!serving)
        {
            booking.BookingDate = date;
            booking.TimeSlot = slot;
            if (booking.IdTable is int assigned) await TableAvailability.RefreshAsync(db, assigned);
        }
        booking.NumberGuests = input.Guests;
        booking.Note = input.Note?.Trim();
        return null;
    }
}
