using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Security;

public sealed class AccessControl(KDContext db, IConfiguration configuration, IHttpContextAccessor? http = null)
{
    public async Task<tblUser?> CurrentAsync(ClaimsPrincipal caller)
    {
        if (caller.Identity?.IsAuthenticated != true || !int.TryParse(caller.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) return null;
        var cacheKey = (typeof(AccessControl), id, "user");
        var items = http?.HttpContext?.Items;
        tblUser? user;
        if (items != null && items.TryGetValue(cacheKey, out var cached)) user = cached as tblUser;
        else
        {
            user = await db.tblUser.AsNoTracking().Where(u => u.IdUser == id && u.IsActive && u.Role != null)
                .Select(u => new tblUser { IdUser = u.IdUser, IdRole = u.IdRole, UserName = u.UserName, IsActive = u.IsActive,
                    FirstName = u.FirstName, LastName = u.LastName, Avatar = u.Avatar,
                    Role = new tblRole { IdRole = u.Role!.IdRole, RoleName = u.Role.RoleName } }).SingleOrDefaultAsync();
            if (items != null) items[cacheKey] = user;
        }
        return user?.Role != null && RoleNames.IsKnown(user.Role.RoleName) && caller.FindAll(ClaimTypes.Role).Count() == 1 &&
            user.Role.RoleName == caller.FindFirstValue(ClaimTypes.Role) ? user : null;
    }
    public bool IsSuperAdmin(tblUser user) => user.IsActive && user.Role?.RoleName == RoleNames.Admin &&
        configuration.GetSection("Security:SuperAdminUserIds").GetChildren().Any(c => int.TryParse(c.Value, out var id) && id == user.IdUser);
    public async Task<bool> AllowedAsync(ClaimsPrincipal caller, string key)
    {
        if (!PermissionCatalog.Known(key)) return false;
        var user = await CurrentAsync(caller);
        if (user == null || !PermissionCatalog.RoleAllowsPermission(user.Role!.RoleName, key)) return false;
        if (IsSuperAdmin(user)) return true;
        var cacheKey = (typeof(AccessControl), user.IdRole, "grants");
        var items = http?.HttpContext?.Items;
        HashSet<string> grants;
        if (items != null && items.TryGetValue(cacheKey, out var cached)) grants = (HashSet<string>)cached!;
        else
        {
            grants = (await db.tblRolePermission.AsNoTracking().Where(p => p.IdRole == user.IdRole && p.IsAllowed)
                .Select(p => p.PermissionKey).ToListAsync()).ToHashSet(StringComparer.Ordinal);
            if (items != null) items[cacheKey] = grants;
        }
        return grants.Contains(key);
    }
    public async Task<bool> RouteAsync(ClaimsPrincipal caller, string controller, string action)
    {
        var items=http?.HttpContext?.Items;
        var cacheKey=(typeof(AccessControl),caller.FindFirstValue(ClaimTypes.NameIdentifier),controller,action);
        if(items!=null&&items.TryGetValue(cacheKey,out var cached))return (bool)cached!;
        var result=await ResolveRouteAsync(caller,controller,action);
        if(items!=null)items[cacheKey]=result;
        return result;
    }
    private async Task<bool> ResolveRouteAsync(ClaimsPrincipal caller, string controller, string action)
    {
        var key = PermissionCatalog.Required(controller, action);
        if (key == null || !await AllowedAsync(caller, PermissionCatalog.Modules[controller]) || !await AllowedAsync(caller, key)) return false;
        var user = await CurrentAsync(caller);
        if (user == null) return false;
        if (!PermissionCatalog.RoleAllows(user.Role!.RoleName, controller, action)) return false;
        if (PermissionCatalog.RestrictedAdministration(controller) && user.Role.RoleName != RoleNames.Admin) return false;
        if (PermissionCatalog.RestrictedAdministration(controller) && !IsSuperAdmin(user) && !configuration.GetSection($"Security:GlobalModulesByUser:{user.IdUser}")
            .GetChildren().Any(c => c.Value == controller)) return false;
        if (controller == "Branch" && action == "Create" && !IsSuperAdmin(user)) return false;
        return IsSuperAdmin(user) || PermissionCatalog.RestrictedAdministration(controller) || await (await BranchesAsync(caller)).AnyAsync();
    }
    public async Task<string?> LandingAsync(ClaimsPrincipal caller)
    {
        foreach (var controller in new[] { "Home", "Book", "Bookings", "Tables", "Delivery", "MenuItem", "Combo", "Promotion", "Branch", "Role", "Employee", "UserBranch", "Customer", "MomoPayments", "Menu", "MenuCategory", "MenuReview", "Contact", "Slider", "RestaurantInfo" })
            if (await RouteAsync(caller, controller, "Index")) return controller;
        return null;
    }
    public async Task<IQueryable<tblBranch>> BranchesAsync(ClaimsPrincipal caller)
    {
        var user = await CurrentAsync(caller);
        if (user == null || !RoleNames.IsEmployee(user.Role!.RoleName)) return db.tblBranch.Where(b => false);
        if (IsSuperAdmin(user)) return db.tblBranch;
        return db.tblBranch.Where(b => b.IsActive && db.tblUserBranch.Any(a => a.IdUser == user.IdUser && a.IdBranch == b.IdBranch && a.IsActive));
    }
}
