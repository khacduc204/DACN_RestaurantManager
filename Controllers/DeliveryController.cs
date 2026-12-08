using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using KD_Restaurant.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
namespace KD_Restaurant.Controllers;

[Authorize]
public sealed class DeliveryController(KDContext db,DeliveryOrderService service,AccessControl access,PromotionCatalogService catalog):Controller
{
    private List<CartItem> Cart()=>HttpContext.Session.GetObjectFromJson<List<CartItem>>("Cart")??[];
    private async Task<DeliveryCheckoutPage> Page(DeliveryCheckoutForm form)
    {
        var page=new DeliveryCheckoutPage{Form=form,Items=Cart(),Branches=await db.BranchDeliverySettings.AsNoTracking().Where(s=>s.IsEnabled&&s.Branch.IsActive).Select(s=>s.Branch).ToListAsync()};
        var products=new ComboCatalog(db);
        foreach(var item in page.Items)
        {
            var product=await products.ProductAsync(item.ProductKey,form.BranchId>0?form.BranchId:null,OrderType.Delivery);
            if(product==null){ModelState.AddModelError("","Một món/Combo không còn khả dụng. Vui lòng cập nhật giỏ hàng.");continue;}
            item.Price=OrderMoney.CatalogPrice(product.Price,product.PriceSale);item.Title=product.Title;item.ComponentSummary=product.Detail;
        }
        if(form.BranchId>0&&page.Items.Count>0)
            try{page.Offers=await catalog.OffersAsync(form.BranchId,OrderMoney.CartTotal(page.Items),OrderMoney.CartTotal(page.Items.Where(c=>c.IdCombo.HasValue)),OrderType.Delivery);}
            catch(OrderValueException e){ModelState.AddModelError("",e.Message);}
        return page;
    }
    public async Task<IActionResult> Checkout()
    {
        var actor=await access.CurrentAsync(User);if(actor?.Role?.RoleName!=RoleNames.Customer)return Forbid();
        try{await new ComboCatalog(db).SelectCartTypeAsync(HttpContext.Session,Cart(),OrderType.Delivery);}
        catch(OrderValueException ex){TempData["BookingError"]=ex.Message;return RedirectToAction("Index","Cart");}
        var key=Guid.NewGuid();HttpContext.Session.SetString("DeliveryRequestKey",key.ToString());HttpContext.Session.Remove("DeliveryQuote");
        var form=new DeliveryCheckoutForm{RequestKey=key,RecipientName=string.Join(" ",new[]{actor.LastName,actor.FirstName}).Trim()};
        var prepared=HttpContext.Session.GetObjectFromJson<KD_Restaurant.ViewModels.AiConversationContext>("AiDeliveryPreparation");
        if(prepared!=null)
        {
            form.BranchId=prepared.BranchId??0;form.PromotionCode=HttpContext.Session.GetString("CartPromotionCode");
            if(prepared.BookingDate.HasValue&&prepared.TimeSlot!=null)
            {form.Mode=DeliveryMode.Scheduled;form.ScheduledLocal=BookingSchedule.Appointment(prepared.BookingDate.Value,prepared.TimeSlot);}
        }
        return View(await Page(form));
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Checkout([Bind(Prefix="Form")]DeliveryCheckoutForm form)
    {
        if(HttpContext.Session.GetString("DeliveryRequestKey")!=form.RequestKey.ToString())return BadRequest("Yêu cầu đã hết hạn. Mở lại giỏ hàng.");
        if(HttpContext.Session.GetInt32("DeliveryCompleted:"+form.RequestKey) is int done)return RedirectToAction(nameof(Details),new{id=done});
        try
        {
            if(ModelState.IsValid)
            {
                if(form.ConfirmOrder)
                {
                    var expected=JsonSerializer.Deserialize<DeliveryQuote>(HttpContext.Session.GetString("DeliveryQuote")??"null")??throw new OrderValueException("Kiểm tra phí giao và tổng tiền trước khi đặt.");
                    var id=await service.CreateAsync(User,form,Cart(),expected);
                    HttpContext.Session.SetInt32("DeliveryCompleted:"+form.RequestKey,id);
                    HttpContext.Session.Remove("Cart");HttpContext.Session.Remove("CartPromotionCode");
                    if(form.PaymentChoice==DeliveryPaymentChoice.Vnpay)return RedirectToAction("Index","Vnpay",new{orderId=id});
                    TempData["DeliverySuccess"]="Đã nhận yêu cầu giao hàng. COD chưa được thu tiền.";return RedirectToAction(nameof(Details),new{id});
                }
                var quote=await service.QuoteAsync(User,form,Cart());HttpContext.Session.SetString("DeliveryQuote",JsonSerializer.Serialize(quote));
                var page=await Page(form);page.Quote=quote;return View(page);
            }
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception e) when(e is OrderValueException or System.ComponentModel.DataAnnotations.ValidationException or DbUpdateConcurrencyException)
        {db.ChangeTracker.Clear();ModelState.AddModelError("",e is DbUpdateConcurrencyException?"Dữ liệu đã thay đổi. Vui lòng kiểm tra lại.":e.Message);}
        HttpContext.Session.Remove("DeliveryQuote");return View(await Page(form));
    }
    public async Task<IActionResult> Index()
    {
        var user=await access.CurrentAsync(User);if(user?.Role?.RoleName!=RoleNames.Customer)return Forbid();
        var orders=await db.tblOrder.AsNoTracking().Include(o=>o.Delivery).ThenInclude(d=>d!.Branch)
            .Where(o=>o.OrderType==OrderType.Delivery&&o.Customer.IdUser==user.IdUser&&o.Customer.IsActive).OrderByDescending(o=>o.IdOrder).Take(100).ToListAsync();return View(orders);
    }
    public async Task<IActionResult> Details(int id)
    {
        try
        {
            var o=await service.ReadAsync(User,id);return View(new DeliveryDetailsPage{Order=o,Events=await db.OrderDeliveryEvents.AsNoTracking().Where(e=>e.IdOrder==id).OrderBy(e=>e.Id).ToListAsync(),
                Ledger=await Ledger(o),Attempts=await db.VnpayPayments.AsNoTracking().Where(p=>p.IdOrder==id).OrderByDescending(p=>p.CreatedAtUtc).ToListAsync(),
                Refunds=await db.VnpayRefunds.AsNoTracking().Where(r=>r.IdOrder==id).OrderByDescending(r=>r.CreatedAtUtc).ToListAsync(),
                CanCancel=o.Delivery!.State==DeliveryState.AwaitingAcceptance&&!o.PaymentTime.HasValue&&!o.HasVoidMarker});
        }catch(UnauthorizedAccessException){return Forbid();}
    }
    private async Task<PaymentLedgerSummary?> Ledger(tblOrder o)
    {var rows=await db.OrderPayments.AsNoTracking().Where(p=>p.IdOrder==o.IdOrder).ToListAsync();return rows.Count==0?null:PaymentLedgerSummary.Calculate(o,rows,providerEvidence:await VnpayStore.EvidenceAsync(db,rows));}
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id,Guid requestKey,string rowVersion,string? reason)
    {
        try{await service.TransitionAsync(User,id,DeliveryState.Cancelled,requestKey,rowVersion,reason,false);TempData["DeliverySuccess"]="Đã hủy yêu cầu giao hàng.";}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception e) when(e is OrderValueException or DbUpdateConcurrencyException){TempData["DeliveryError"]=e is DbUpdateConcurrencyException?"Đơn đã thay đổi; vui lòng tải lại.":e.Message;}
        return RedirectToAction(nameof(Details),new{id});
    }
}
