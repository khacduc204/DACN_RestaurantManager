using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public static class PromotionCustomerIdentity
{
    // Never accept customer IDs, contact fields or stale role claims as proof of identity.
    public static async Task<int> RequireAsync(KDContext db, ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true ||
            !int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
            throw new OrderValueException("Vui lòng đăng nhập để sử dụng mã khuyến mãi.");
        var active = await db.tblUser.AnyAsync(u => u.IdUser == id && u.IsActive);
        var customers = await db.tblCustomer.Where(c => c.IdUser == id && c.IsActive)
            .Select(c => c.IdCustomer).Take(2).ToListAsync();
        if (!active || customers.Count != 1)
            throw new OrderValueException("Tài khoản chưa có hồ sơ khách hàng hợp lệ. Vui lòng liên hệ nhà hàng.");
        return customers[0];
    }

    internal static async Task<int> RequireOrderAsync(KDContext db, tblOrder order)
    {
        if (order.IdCustomer is not > 0 || OrderBusinessContext.Resolve(order).CustomerId != order.IdCustomer)
            throw new OrderValueException("Không xác minh được khách hàng của đơn khuyến mãi.");
        var customer = await db.tblCustomer.Where(c => c.IdCustomer == order.IdCustomer && c.IsActive &&
            c.IdUser != null && db.tblUser.Any(u => u.IdUser == c.IdUser && u.IsActive))
            .Select(c => new { c.IdCustomer, c.IdUser }).SingleOrDefaultAsync();
        if (customer == null || await db.tblCustomer.CountAsync(c => c.IdUser == customer.IdUser && c.IsActive) != 1)
            throw new OrderValueException("Đơn khuyến mãi cần hồ sơ khách hàng liên kết tài khoản đang hoạt động.");
        return customer.IdCustomer;
    }
}
