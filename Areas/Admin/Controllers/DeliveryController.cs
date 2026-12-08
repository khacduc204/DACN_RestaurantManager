using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Areas.Admin.Controllers;

[Area("Admin"),Authorize]
public sealed class DeliveryController(KDContext db,AccessControl access,DeliveryOrderService service):Controller
{
    public async Task<IActionResult> Index(string? search,int? branchId,DeliveryState? state,int page=1)
    {
        var branches=await access.BranchesAsync(User);ViewBag.Branches=await branches.Where(b=>b.IsActive).ToListAsync();
        // Order auto-includes Delivery. Suppress that inverse edge only for this
        // read graph, and explicitly retain Promotion for the payable calculation.
        var q=db.OrderDeliveries.AsNoTracking().IgnoreAutoIncludes().Include(d=>d.Branch)
            .Include(d=>d.Order).ThenInclude(o=>o.Promotion).Where(d=>branches.Any(b=>b.IdBranch==d.IdBranch));
        if(branchId.HasValue)q=q.Where(d=>d.IdBranch==branchId);
        if(state.HasValue)q=q.Where(d=>d.State==state);
        if(!string.IsNullOrWhiteSpace(search)){var term=search.Trim();var id=int.TryParse(term.TrimStart('#'),out var n)?n:0;q=q.Where(d=>d.IdOrder==id||d.RecipientName.Contains(term)||d.Phone.Contains(term));}
        ViewBag.Page=Math.Max(1,page);ViewBag.HasNext=await q.CountAsync()>Math.Max(1,page)*30;
        return View(await q.OrderByDescending(d=>d.IdOrder).Skip((Math.Clamp(page,1,100000)-1)*30).Take(30).ToListAsync());
    }
    private async Task<DeliveryDetailsPage> Page(int id)
    {
        var o=await service.ReadAsync(User,id,true);var rows=await db.OrderPayments.AsNoTracking().Where(p=>p.IdOrder==id).ToListAsync();
        var next=new List<DeliveryState>();foreach(var s in DeliveryPolicy.Next(o.Delivery!.State))
            if(await access.AllowedAsync(User,PermissionKeys.BookingManagement+(s is DeliveryState.Cancelled or DeliveryState.Failed?".cancel":".confirm")))next.Add(s);
        return new(){Order=o,Events=await db.OrderDeliveryEvents.AsNoTracking().Where(e=>e.IdOrder==id).OrderBy(e=>e.Id).ToListAsync(),NextStates=next,
            Attempts=await db.VnpayPayments.AsNoTracking().Where(p=>p.IdOrder==id).OrderByDescending(p=>p.CreatedAtUtc).ToListAsync(),
            Refunds=await db.VnpayRefunds.AsNoTracking().Where(r=>r.IdOrder==id).OrderByDescending(r=>r.CreatedAtUtc).ToListAsync(),
            Ledger=rows.Count==0?null:PaymentLedgerSummary.Calculate(o,rows,providerEvidence:await VnpayStore.EvidenceAsync(db,rows)),
            CanCollect=o.Delivery.PaymentChoice==DeliveryPaymentChoice.Cod&&await access.RouteAsync(User,"Delivery","Collect")&&!o.PaymentTime.HasValue&&!o.HasVoidMarker&&o.Delivery.State is DeliveryState.OutForDelivery or DeliveryState.Delivered};
    }
    public async Task<IActionResult> Details(int id){try{return View(await Page(id));}catch(UnauthorizedAccessException){return Forbid();}}
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Transition(int id,DeliveryState state,Guid requestKey,string rowVersion,string? reason)
    {
        try{await service.TransitionAsync(User,id,state,requestKey,rowVersion,reason,true);TempData["DeliverySuccess"]="Đã cập nhật trạng thái giao hàng.";}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception e) when(e is OrderValueException or DbUpdateConcurrencyException){TempData["DeliveryError"]=e is DbUpdateConcurrencyException?"Đơn đã thay đổi. Tải lại trước khi thao tác.":e.Message;}
        return RedirectToAction(nameof(Details),new{id});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Collect(int id,Guid requestKey,string rowVersion,bool received)
    {
        try{await service.CollectAsync(User,id,requestKey,rowVersion,received);TempData["DeliverySuccess"]="Đã ghi nhận thực thu COD. Trạng thái giao hàng được giữ nguyên.";}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception e) when(e is OrderValueException or DbUpdateConcurrencyException){TempData["DeliveryError"]=e is DbUpdateConcurrencyException?"Đơn đã thay đổi. Vui lòng tải lại.":e.Message;}
        return RedirectToAction(nameof(Details),new{id});
    }
    public async Task<IActionResult> Settings(int branchId)
    {
        var scope=await access.BranchesAsync(User);ViewBag.Branches=await scope.Where(b=>b.IsActive).ToListAsync();
        if(branchId==0)return View(new DeliverySettingForm());
        if(!await scope.AnyAsync(b=>b.IdBranch==branchId&&b.IsActive))return Forbid();
        var s=await db.BranchDeliverySettings.AsNoTracking().SingleOrDefaultAsync(s=>s.IdBranch==branchId);
        return View(new DeliverySettingForm{BranchId=branchId,IsEnabled=s?.IsEnabled??false,FlatFee=s?.FlatFee??0,FreeShippingThreshold=s?.FreeShippingThreshold,RowVersion=s==null?null:Convert.ToBase64String(s.RowVersion)});
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Settings(DeliverySettingForm form)
    {
        var branches=await access.BranchesAsync(User);if(!await branches.AnyAsync(b=>b.IdBranch==form.BranchId&&b.IsActive))return Forbid();
        if(ModelState.IsValid)try
        {
            await using var tx=await PaymentTransaction.BeginAsync(db);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT IdBranch FROM dbo.tblBranchDeliverySetting WITH(UPDLOCK,HOLDLOCK) WHERE IdBranch={form.BranchId}");
            var s=await db.BranchDeliverySettings.SingleOrDefaultAsync(s=>s.IdBranch==form.BranchId);
            if(s==null)
            {if(!string.IsNullOrEmpty(form.RowVersion))throw new OrderValueException("Cấu hình đã thay đổi.");s=new(){IdBranch=form.BranchId};db.BranchDeliverySettings.Add(s);}
            else DeliveryOrderService.CheckVersion(s.RowVersion,form.RowVersion??"");
            s.IsEnabled=form.IsEnabled;s.FlatFee=form.FlatFee;s.FreeShippingThreshold=form.FreeShippingThreshold;s.UpdatedAtUtc=DateTime.UtcNow;
            await db.SaveChangesAsync();await tx.CommitAsync();TempData["DeliverySuccess"]="Đã lưu cấu hình giao hàng; đơn cũ giữ nguyên phí snapshot.";
            return RedirectToAction(nameof(Settings),new{branchId=form.BranchId});
        }
        catch(Exception e) when(e is OrderValueException or DbUpdateConcurrencyException){ModelState.AddModelError("",e is DbUpdateConcurrencyException?"Cấu hình đã thay đổi. Vui lòng tải lại.":e.Message);}
        ViewBag.Branches=await branches.Where(b=>b.IsActive).ToListAsync();return View(form);
    }
    public async Task<IActionResult> Invoice(int id)
    {
        try
        {
            var p=await Page(id);
            if(!p.Order.PaymentTime.HasValue||p.Order.HasVoidMarker||p.Order.PayableAmount>0&&p.Ledger?.FullyCollected!=true)
                return BadRequest("Chưa đủ bằng chứng thu tiền để phát hành hóa đơn thanh toán.");
            return View(p);
        }catch(UnauthorizedAccessException){return Forbid();}
    }
}
