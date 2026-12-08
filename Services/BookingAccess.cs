using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Extensions;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public static class BookingAccess
{
    public static void GrantCreated(ISession session, int bookingId)
    {
        var ids = session.GetObjectFromJson<List<int>>("CreatedBookingIds") ?? new();
        session.SetObjectAsJson("CreatedBookingIds", ids.Append(bookingId).Distinct().TakeLast(50).ToList());
    }
    public static IQueryable<tblBooking> Own(KDContext db, ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true || !int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
            return db.tblBooking.Where(b => false);
        return db.tblBooking.Where(b => b.Customer != null && b.Customer.IdUser == id && b.Customer.IsActive &&
            db.tblUser.Any(u => u.IdUser == id && u.IsActive));
    }
    public static async Task<bool> CanReadAsync(KDContext db, ClaimsPrincipal user, ISession session, int id)
    {
        if (user.Identity?.IsAuthenticated == true) return await Own(db, user).AnyAsync(b => b.IdBooking == id);
        return (session.GetObjectFromJson<List<int>>("CreatedBookingIds") ?? new()).Contains(id) &&
            await db.tblBooking.AnyAsync(b => b.IdBooking == id && b.Customer != null && b.Customer.IdUser == null);
    }
}
