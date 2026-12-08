using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Security;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Areas.Admin.Controllers;

[Area("Admin"),Authorize,PermissionAuthorize(PermissionKeys.MenuCatalog)]
public sealed class ComboController(KDContext db,IWebHostEnvironment environment,AccessControl access):Controller
{
    public async Task<IActionResult> Index(string? search,int? branchId,bool? active)
    {
        var query=db.Combos.AsNoTracking().Include(c=>c.Items).ThenInclude(i=>i.MenuItem).Include(c=>c.Branches).AsQueryable();
        if(!string.IsNullOrWhiteSpace(search))query=query.Where(c=>c.Name.Contains(search));
        if(branchId.HasValue)query=query.Where(c=>c.ApplyToAllBranches||c.Branches.Any(b=>b.IdBranch==branchId));
        if(active.HasValue)query=query.Where(c=>c.IsActive==active);
        ViewBag.Branches=await db.tblBranch.AsNoTracking().Where(b=>b.IsActive).ToListAsync();
        return View(await query.OrderBy(c=>c.Name).ToListAsync());
    }
    public async Task<IActionResult> Create()=>View("Form",await Options(new()));
    public async Task<IActionResult> Edit(int id)
    {
        var c=await db.Combos.AsNoTracking().Include(c=>c.Items).Include(c=>c.Branches).SingleOrDefaultAsync(c=>c.IdCombo==id);
        if(c==null)return NotFound();
        return View("Form",await Options(new(){Id=id,Name=c.Name,Description=c.Description,Price=c.Price,IsActive=c.IsActive,
            Image=c.Image,OrderTypeScope=c.OrderTypeScope,ApplyToAllBranches=c.ApplyToAllBranches,RowVersion=Convert.ToBase64String(c.RowVersion),
            Items=c.Items.Select(i=>new ComboComponentForm{IdMenuItem=i.IdMenuItem,Quantity=i.Quantity}).ToList(),BranchIds=c.Branches.Select(b=>b.IdBranch).ToList()}));
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(ComboForm form,IFormFile? imageFile)
    {
        if(!await access.RouteAsync(User,"Combo",form.Id==0?"Create":"Edit"))return Forbid();
        try
        {
            if(!ModelState.IsValid)throw new OrderValueException("Kiểm tra tên, giá và mô tả Combo.");
            var selected=form.Items.Where(i=>i.Quantity!=0).ToArray();
            if(selected.Length==0||selected.Any(i=>i.Quantity<1||i.IdMenuItem<=0)||selected.Select(i=>i.IdMenuItem).Distinct().Count()!=selected.Length)
                throw new OrderValueException("Chọn món có sẵn và số lượng dương, không trùng thành phần.");
            var ids=selected.Select(i=>i.IdMenuItem).ToArray();
            await using var tx=await PaymentTransaction.BeginAsync(db);
            if(form.Id>0)await db.Database.ExecuteSqlInterpolatedAsync($"SELECT IdCombo FROM dbo.tblCombo WITH(UPDLOCK,HOLDLOCK) WHERE IdCombo={form.Id}");
            if(await db.tblMenuItem.CountAsync(m=>ids.Contains(m.IdMenuItem)&&m.IsActive&&m.Category!=null&&m.Category.IsActive)!=ids.Length)
                throw new OrderValueException("Có món hoặc nhóm món không còn hoạt động.");
            var branches=form.ApplyToAllBranches?new List<int>():form.BranchIds.Distinct().ToList();
            if(!form.ApplyToAllBranches&&branches.Count==0||await db.tblBranch.CountAsync(b=>branches.Contains(b.IdBranch)&&b.IsActive)!=branches.Count)
                throw new OrderValueException("Chọn chi nhánh đang hoạt động.");
            var combo=form.Id==0?new tblCombo():await db.Combos.Include(c=>c.Items).Include(c=>c.Branches).SingleOrDefaultAsync(c=>c.IdCombo==form.Id)??throw new OrderValueException("Không tìm thấy Combo.");
            if(form.Id>0)db.Entry(combo).Property(c=>c.RowVersion).OriginalValue=Convert.FromBase64String(form.RowVersion??"");
            combo.Name=form.Name.Trim();combo.Description=form.Description?.Trim();combo.Price=form.Price;
            combo.OrderTypeScope=form.OrderTypeScope;
            combo.IsActive=form.IsActive;combo.ApplyToAllBranches=form.ApplyToAllBranches;
            if(imageFile is {Length:>0})
            {
                var ext=Path.GetExtension(imageFile.FileName).ToLowerInvariant();
                if(imageFile.Length>5*1024*1024||ext is not(".jpg" or ".jpeg" or ".png" or ".webp"))throw new OrderValueException("Ảnh JPG/PNG/WebP tối đa 5 MB.");
                var folder=Path.Combine(environment.WebRootPath,"uploads","combos");Directory.CreateDirectory(folder);
                var file=Guid.NewGuid().ToString("N")+ext;
                await using(var stream=System.IO.File.Create(Path.Combine(folder,file)))await imageFile.CopyToAsync(stream);
                combo.Image="/uploads/combos/"+file;
            }
            foreach(var old in combo.Items.Where(i=>!ids.Contains(i.IdMenuItem)).ToArray())db.ComboItems.Remove(old);
            foreach(var component in selected)
            {
                var row=combo.Items.SingleOrDefault(i=>i.IdMenuItem==component.IdMenuItem);
                if(row==null)combo.Items.Add(new(){IdMenuItem=component.IdMenuItem,Quantity=component.Quantity});else row.Quantity=component.Quantity;
            }
            foreach(var old in combo.Branches.Where(b=>!branches.Contains(b.IdBranch)).ToArray())db.ComboBranches.Remove(old);
            foreach(var id in branches.Where(id=>!combo.Branches.Any(b=>b.IdBranch==id)))combo.Branches.Add(new(){IdBranch=id});
            if(form.Id==0){combo.CreatedAtUtc=DateTime.UtcNow;db.Combos.Add(combo);}else combo.UpdatedAtUtc=DateTime.UtcNow;
            await db.SaveChangesAsync();await tx.CommitAsync();return RedirectToAction(nameof(Index));
        }
        catch(Exception e)when(e is OrderValueException or FormatException or DbUpdateException)
        {ModelState.AddModelError("",e is OrderValueException?e.Message:"Dữ liệu đã thay đổi hoặc đang được sử dụng. Tải lại trước khi lưu.");return View("Form",await Options(form));}
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id,string version)
    {
        await using var tx=await PaymentTransaction.BeginAsync(db);
        var c=await db.Combos.Include(c=>c.Items).Include(c=>c.Branches).SingleOrDefaultAsync(c=>c.IdCombo==id);
        if(c==null)return NotFound();
        if(await db.tblOrder_detail.AnyAsync(d=>d.IdCombo==id)){TempData["ComboNotice"]="Combo đã có lịch sử: hãy ngừng bán thay vì xóa.";return RedirectToAction(nameof(Edit),new{id});}
        try{db.Entry(c).Property(c=>c.RowVersion).OriginalValue=Convert.FromBase64String(version);db.ComboItems.RemoveRange(c.Items);db.ComboBranches.RemoveRange(c.Branches);db.Combos.Remove(c);await db.SaveChangesAsync();await tx.CommitAsync();}
        catch(Exception e)when(e is DbUpdateException or FormatException){TempData["ComboNotice"]="Không xóa được: dữ liệu đã thay đổi hoặc đang được sử dụng.";}
        return RedirectToAction(nameof(Index));
    }
    private async Task<ComboForm> Options(ComboForm f)
    {
        f.Menu=await db.tblMenuItem.AsNoTracking().OrderBy(m=>m.Title).ToListAsync();
        f.Branches=await db.tblBranch.AsNoTracking().Where(b=>b.IsActive).ToListAsync();return f;
    }
}
