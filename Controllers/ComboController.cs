using KD_Restaurant.Models;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Controllers;
public sealed class ComboController(KDContext db):Controller
{
    public async Task<IActionResult> Index(int? branchId)
    {
        if(branchId.HasValue&&!await db.tblBranch.AnyAsync(b=>b.IdBranch==branchId&&b.IsActive))return BadRequest();
        ViewBag.Branches=await db.tblBranch.AsNoTracking().Where(b=>b.IsActive).ToListAsync();ViewBag.BranchId=branchId;
        return View(await new ComboCatalog(db).ForDisplay(branchId).OrderBy(c=>c.Name).ToListAsync());
    }
}
