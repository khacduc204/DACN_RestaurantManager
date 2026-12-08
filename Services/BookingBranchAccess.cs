using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public enum BookingBranchOperation { CheckIn, AssignTable, Cancel, SettleOrder, FinishBooking, CreateOrder, WalkIn, VoidOrder, ReconcilePayment }

public static class BookingBranchAccess
{
    internal static IQueryable<tblBooking> ReadableBookingHistory(KDContext db, IQueryable<tblBranch> branches) =>
        db.tblBooking.Where(b => b.CheckoutCompleted && branches.Any(branch => branch.IdBranch == b.IdBranch) &&
            (!b.IdTable.HasValue || db.tblTables.Any(t => t.IdTable == b.IdTable && t.Area != null && t.Area.IdBranch == b.IdBranch)) &&
            (!b.IdCustomer.HasValue || db.tblCustomer.Any(c => c.IdCustomer == b.IdCustomer)) &&
            !b.tblOrder.Any(o => o.IdCustomer != b.IdCustomer || (o.IdTable.HasValue &&
                !db.tblTables.Any(t => t.IdTable == o.IdTable && t.Area != null && t.Area.IdBranch == b.IdBranch))));

    public static IQueryable<tblBranch> ScopedBranches(KDContext db, IConfiguration configuration, ClaimsPrincipal caller)
    {
        if (!TryGetEmployee(caller, out var userId, out var role)) return db.tblBranch.Where(b => false);
        var super = role == RoleNames.Admin && configuration.GetSection("Security:SuperAdminUserIds").GetChildren()
            .Any(c => int.TryParse(c.Value, out var id) && id == userId);
        return db.tblBranch.Where(b => (super || (b.IsActive && db.tblUserBranch.Any(a => a.IdUser == userId && a.IdBranch == b.IdBranch && a.IsActive))) && db.tblUser.Any(u =>
            u.IdUser == userId && u.IsActive && u.Role != null && u.Role.RoleName == role));
    }

    public static IQueryable<tblBranch> ReadableBranches(KDContext db, IConfiguration configuration,
        ClaimsPrincipal caller, string permissionKey)
    {
        if (!KD_Restaurant.Security.PermissionCatalog.Known(permissionKey) || !TryGetEmployee(caller, out var userId, out _))
            return db.tblBranch.Where(b => false);
        var superIds = configuration.GetSection("Security:SuperAdminUserIds").GetChildren()
            .Select(c => int.TryParse(c.Value, out var id) ? id : 0).ToArray();
        return ScopedBranches(db, configuration, caller).Where(b => b.IsActive && db.tblUser.Any(u => u.IdUser == userId &&
            ((u.Role != null && u.Role.RoleName == RoleNames.Admin && superIds.Contains(u.IdUser)) ||
             db.tblRolePermission.Any(p => p.IdRole == u.IdRole && p.PermissionKey == permissionKey && p.IsAllowed))));
    }

    public static async Task<int?> GetAuthorizedUserIdAsync(KDContext db, IConfiguration configuration,
        ClaimsPrincipal caller, tblBranch? branch, BookingBranchOperation operation)
    {
        if (branch is not { IsActive: true } || !TryGetEmployee(caller, out var userId, out _)) return null;
        var (controller, action) = operation switch
        {
            BookingBranchOperation.CheckIn => ("Bookings", "CheckIn"),
            BookingBranchOperation.AssignTable => ("Bookings", "AssignTable"),
            BookingBranchOperation.Cancel => ("Bookings", "Cancel"),
            BookingBranchOperation.SettleOrder => ("Bookings", "SettleOrder"),
            BookingBranchOperation.ReconcilePayment => ("MomoPayments", "Reconcile"),
            BookingBranchOperation.FinishBooking => ("Bookings", "FinishBooking"),
            BookingBranchOperation.CreateOrder => ("Bookings", "CreateAdditionalOrder"),
            BookingBranchOperation.WalkIn => ("Book", "CreateWalkIn"),
            BookingBranchOperation.VoidOrder => ("Bookings", "VoidOrder"), _ => ("", "")
        };
        var access = new KD_Restaurant.Security.AccessControl(db, configuration);
        return await access.RouteAsync(caller, controller, action) && await ScopedBranches(db, configuration, caller)
            .AnyAsync(b => b.IdBranch == branch.IdBranch) ? userId : null;
    }

    private static bool TryGetEmployee(ClaimsPrincipal caller, out int userId, out string? role)
    {
        role = caller.FindFirstValue(ClaimTypes.Role);
        userId = 0;
        return caller.Identity?.IsAuthenticated == true && RoleNames.IsEmployee(role) && caller.FindAll(ClaimTypes.Role).Count() == 1 &&
            int.TryParse(caller.FindFirstValue(ClaimTypes.NameIdentifier), out userId) && userId > 0;
    }
}
