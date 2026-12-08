using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Services;

public sealed record OrderIdentity(OrderType Type,int BranchId,int? CustomerId);
public static class OrderBusinessContext
{
    public static OrderIdentity Resolve(tblOrder order)
    {
        DeliveryMoney.AssertKind(order);
        if(order.OrderType==OrderType.Delivery)
        {
            var d=order.Delivery??throw new OrderValueException("Thiếu Delivery; không bỏ guard khi Booking NULL.");
            if(d.IdBranch<=0||d.IdOrder!=order.IdOrder)throw new OrderValueException("Liên kết giao hàng không hợp lệ.");
            return new(order.OrderType,d.IdBranch,order.IdCustomer);
        }
        var b=order.Booking??throw new OrderValueException("Đơn tại nhà hàng cần Booking hợp lệ.");
        if(b.IdBranch is not >0||b.IdCustomer!=order.IdCustomer||order.IdBooking.HasValue&&order.IdBooking!=b.IdBooking||order.IdOrder>0&&!order.IdBooking.HasValue)
            throw new OrderValueException("Liên kết Booking/khách hàng không hợp lệ.");
        return new(order.OrderType,b.IdBranch.Value,order.IdCustomer);
    }
    public static tblBranch? Branch(tblOrder order)=>order.OrderType==OrderType.Delivery?order.Delivery?.Branch:order.Booking?.Branch;
    public static async Task<OrderIdentity> RequireAccessAsync(KDContext db,AccessControl access,ClaimsPrincipal caller,int orderId,string? employeePermission=null)
    {
        var actor=await access.CurrentAsync(caller)??throw new UnauthorizedAccessException();
        var order=await db.tblOrder.AsNoTracking().Include(o=>o.Booking).ThenInclude(b=>b.Branch).Include(o=>o.Delivery).ThenInclude(d=>d!.Branch)
            .SingleOrDefaultAsync(o=>o.IdOrder==orderId)??throw new UnauthorizedAccessException();
        var context=Resolve(order);
        if(Branch(order)?.IsActive!=true)throw new UnauthorizedAccessException();
        if(actor.Role?.RoleName==RoleNames.Customer&&employeePermission==null&&context.CustomerId.HasValue&&
            await db.tblCustomer.AnyAsync(c=>c.IdCustomer==context.CustomerId&&c.IdUser==actor.IdUser&&c.IsActive))return context;
        if(employeePermission!=null&&await access.AllowedAsync(caller,employeePermission)&&
            await (await access.BranchesAsync(caller)).AnyAsync(b=>b.IdBranch==context.BranchId))return context;
        throw new UnauthorizedAccessException();
    }
}
