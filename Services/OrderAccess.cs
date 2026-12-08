using System.Security.Claims;
using KD_Restaurant.Extensions;
using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public static class OrderAccess
{
    private const string SessionKey = "CreatedOrderIds";

    public static void GrantCreatedOrder(ISession session, int orderId)
    {
        var orders = session.GetObjectFromJson<List<int>>(SessionKey) ?? new();
        orders.Remove(orderId);
        orders.Add(orderId);
        session.SetObjectAsJson(SessionKey, orders.TakeLast(50).ToList());
    }

    public static async Task RevokeAccountOrdersAsync(KDContext context, ISession session)
    {
        var orders = session.GetObjectFromJson<List<int>>(SessionKey) ?? new();
        // Remove first so a failed lookup cannot leave account grants in the session.
        session.Remove(SessionKey);
        if (orders.Count == 0) return;

        var guestOrders = await context.tblOrder
            .Where(o => orders.Contains(o.IdOrder) && o.Booking != null &&
                o.Booking.Customer != null && o.Booking.Customer.IdUser == null)
            .Select(o => o.IdOrder).ToListAsync();
        if (guestOrders.Count > 0)
            session.SetObjectAsJson(SessionKey, orders.Where(guestOrders.Contains).TakeLast(50).ToList());
    }

    public static async Task<bool> CanAccessAsync(KDContext context, ClaimsPrincipal user, ISession session, int orderId)
    {
        if (user.Identity?.IsAuthenticated == true)
        {
            if (!int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return false;
            return await context.tblUser.AnyAsync(u => u.IdUser == userId && u.IsActive) &&
                await context.tblOrder.AnyAsync(o => o.IdOrder == orderId && o.Booking != null &&
                    o.Booking.Customer != null && o.Booking.Customer.IdUser == userId);
        }
        // These IDs are written only after PlaceOrder commits; never taken from request input.
        return (session.GetObjectFromJson<List<int>>(SessionKey) ?? new()).Contains(orderId) &&
            await context.tblOrder.AnyAsync(o => o.IdOrder == orderId && o.Booking != null &&
                o.Booking.Customer != null && o.Booking.Customer.IdUser == null);
    }
}
