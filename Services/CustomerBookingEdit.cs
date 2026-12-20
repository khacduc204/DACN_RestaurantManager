using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

internal static class CustomerBookingEdit
{
    // Reject even historical payment attempts. Editing never reopens an intent or reprices an order.
    internal static async Task<HashSet<int>> EligibleAsync(KDContext db, ClaimsPrincipal user, int[] ids)
    {
        if (ids.Length == 0 || !user.IsInRole(RoleNames.Customer)) return [];
        var candidates = BookingAccess.Own(db, user).AsNoTracking().Where(b =>
            ids.Contains(b.IdBooking) && b.CheckoutCompleted && b.isActive && b.IdStatus == 1 &&
            b.Customer.IdUser != null && db.tblUser.Any(u => u.IdUser == b.Customer.IdUser && u.Role != null && u.Role.RoleName == RoleNames.Customer) &&
            b.IdBranch != null && b.Branch.IsActive && b.IdTable == null && b.ServiceStartedAtUtc == null &&
            b.ServiceEndedAtUtc == null && b.FinishedByUserId == null && (b.PrePayment ?? 0) == 0 &&
            !db.BookingConfirmations.Any(c => c.BookingId == b.IdBooking) &&
            !db.BookingCancellations.Any(c => c.BookingId == b.IdBooking) &&
            !db.BookingRefundRequests.Any(r => r.BookingId == b.IdBooking) &&
            !db.Set<BookingRefundObligation>().Any(r => r.BookingId == b.IdBooking));
        var rows = await candidates.Select(b => new { b.IdBooking, b.IdCustomer, b.BookingDate, b.TimeSlot }).ToListAsync();
        var now = BookingSchedule.VietnamNow;
        var owners = rows.Where(b => BookingSchedule.Appointment(b.BookingDate, b.TimeSlot) > now)
            .ToDictionary(b => b.IdBooking, b => b.IdCustomer);
        if (owners.Count == 0) return [];
        var orders = await db.tblOrder.AsNoTracking().Where(o => o.IdBooking.HasValue && ids.Contains(o.IdBooking.Value))
            .Select(o => new { o.IdBooking, o.IdOrder, o.IdCustomer, o.Status, o.OrderType, o.IdTable, o.TimeIn, o.TimeOut,
                o.VoidedAtUtc, o.VoidReason, o.VoidedByUserId, o.PaymentTime, o.PaymentMethod, o.TotalCost,
                o.PointsEarned, o.PointsRedeemed, o.RedeemAmount, o.DeliveryFeeAmount }).ToListAsync();
        var allowed = owners.Keys.ToHashSet();
        foreach (var o in orders)
        {
            var id = o.IdBooking!.Value;
            if (!owners.TryGetValue(id, out var owner) || o.IdCustomer != owner || o.Status != 1 ||
                o.OrderType != OrderType.DineIn || o.IdTable != null || o.TimeIn != null || o.TimeOut != null ||
                o.VoidedAtUtc != null || o.VoidReason != null || o.VoidedByUserId != null ||
                o.PaymentTime != null || o.TotalCost != null || o.DeliveryFeeAmount != 0 ||
                o.PaymentMethod is not (null or "" or "Thanh toán tại nhà hàng" or "Chuyển khoản ngân hàng") ||
                (o.PointsEarned ?? 0) != 0 || (o.PointsRedeemed ?? 0) != 0 || (o.RedeemAmount ?? 0) != 0)
                allowed.Remove(id);
        }
        var orderIds = orders.Where(o => allowed.Contains(o.IdBooking!.Value)).Select(o => o.IdOrder).ToArray();
        if (orderIds.Length == 0) return allowed;
        var evidence = db.OrderPayments.Select(x => x.IdOrder)
            .Concat(db.VnpayPayments.Select(x => x.IdOrder))
            .Concat(db.VnpayRefunds.Select(x => x.IdOrder))
            .Concat(db.tblMomoPayment.Select(x => x.IdOrder))
            .Concat(db.tblOrderPromotion.Select(x => x.IdOrder))
            .Concat(db.tblPromotionUsage.Select(x => x.IdOrder))
            .Concat(db.tblPointHistory.Where(x => x.ReferenceId.HasValue).Select(x => x.ReferenceId!.Value));
        if (await TenderStore.AvailableAsync(db))
            evidence = evidence.Concat(db.PaymentTenders.Select(x => x.IdOrder));
        var blocked = await evidence.Where(id => orderIds.Contains(id)).Distinct().ToListAsync();
        foreach (var o in orders.Where(o => blocked.Contains(o.IdOrder))) allowed.Remove(o.IdBooking!.Value);
        return allowed;
    }

    // Reject stale forms without adding a column. Eligibility is always checked separately under SQL locks.
    internal static string Version(tblBooking b) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { b.IdBooking, b.IdCustomer, b.IdBranch, b.BookingDate, b.TimeSlot, b.NumberGuests, b.Note })));
}
