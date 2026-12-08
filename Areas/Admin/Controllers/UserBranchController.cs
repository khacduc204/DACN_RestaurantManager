using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Areas.Admin.Controllers;

[Area("Admin"), Authorize, PermissionAuthorize(PermissionKeys.EmployeeManagement)]
public sealed class UserBranchController(KDContext db, AccessControl access, UserBranchService service) : Controller
{
    public async Task<IActionResult> Index()
    {
        var actor = await access.CurrentAsync(User);
        if (actor == null) return Forbid();
        var scope = await access.BranchesAsync(User);
        var users = db.tblUser.AsNoTracking().Where(u => u.Role != null &&
            (u.Role.RoleName == RoleNames.Admin || u.Role.RoleName == RoleNames.Manager || u.Role.RoleName == RoleNames.Staff));
        if (!access.IsSuperAdmin(actor)) users = users.Where(u => u.IdUser != actor.IdUser && u.Role!.RoleName != RoleNames.Admin &&
            db.tblUserBranch.Any(a => a.IdUser == u.IdUser && a.IsActive && scope.Any(b => b.IdBranch == a.IdBranch)) &&
            !db.tblUserBranch.Any(a => a.IdUser == u.IdUser && a.IsActive && !scope.Any(b => b.IdBranch == a.IdBranch)));
        var rows = await users.OrderBy(u => u.IdUser).Select(u => new UserBranchEmployeeRow {
            IdUser=u.IdUser,UserName=u.UserName,DisplayName=(u.LastName ?? "")+" "+(u.FirstName ?? ""),RoleName=u.Role!.RoleName,IsActive=u.IsActive,
            BranchNames=db.tblUserBranch.Where(a => a.IdUser==u.IdUser && a.IsActive).OrderBy(a=>a.IdBranch).Select(a=>a.Branch.BranchName ?? "").ToList()
        }).ToListAsync();
        foreach (var row in rows) row.IsSuperAdmin=access.IsSuperAdmin(new tblUser {IdUser=row.IdUser,IsActive=row.IsActive,Role=new tblRole {RoleName=row.RoleName}});
        return View(rows);
    }
    public async Task<IActionResult> Edit(int id)
    {
        var model=await Load(id); return model==null ? Forbid() : View(model);
    }
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, UserBranchEditModel model)
    {
        if (id != model.IdUser || !ModelState.IsValid) return BadRequest();
        try { await service.SaveAsync(User,id,model.BranchIds,model.ConfirmChanges,model.ConfirmRevokeAll,model.AssignmentVersion); TempData["BranchSuccess"]="Đã cập nhật phân công. Quyền truy cập áp dụng từ request kế tiếp."; return RedirectToAction(nameof(Index)); }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (OrderValueException ex) { ModelState.AddModelError("",ex.Message); }
        catch (DbUpdateException) { ModelState.AddModelError("","Không lưu được phân công. Tải lại trang để kiểm tra dữ liệu mới nhất."); }
        var fresh=await Load(id); return fresh==null ? Forbid() : View(fresh);
    }
    private async Task<UserBranchEditModel?> Load(int id)
    {
        var actor=await access.CurrentAsync(User); if(actor==null || actor.IdUser==id) return null;
        var user=await db.tblUser.AsNoTracking().Where(u=>u.IdUser==id && u.Role!=null)
            .Select(u=>new tblUser {IdUser=u.IdUser,UserName=u.UserName,FirstName=u.FirstName,LastName=u.LastName,IsActive=u.IsActive,Role=new tblRole {RoleName=u.Role!.RoleName}}).SingleOrDefaultAsync();
        if(user==null || !RoleNames.IsEmployee(user.Role?.RoleName) || access.IsSuperAdmin(user)) return null;
        var rows=await db.tblUserBranch.AsNoTracking().Where(a=>a.IdUser==id).ToListAsync(); var scope=await access.BranchesAsync(User);
        if(!access.IsSuperAdmin(actor) && (user.Role!.RoleName==RoleNames.Admin || rows.Any(a=>a.IsActive && !scope.Any(b=>b.IdBranch==a.IdBranch)))) return null;
        return new UserBranchEditModel {IdUser=id,UserName=user.UserName,DisplayName=(user.LastName+" "+user.FirstName).Trim(),RoleName=user.Role!.RoleName,IsActive=user.IsActive,
            BranchIds=rows.Where(a=>a.IsActive).Select(a=>a.IdBranch).ToList(),Options=await scope.Where(b=>b.IsActive).OrderBy(b=>b.BranchName).ToListAsync(),AssignmentVersion=UserBranchService.Version(rows)};
    }
}
