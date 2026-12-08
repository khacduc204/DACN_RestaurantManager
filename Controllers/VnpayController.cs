using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KD_Restaurant.Controllers;

[Authorize(Roles="Customer")]
public sealed class VnpayController(VnpayPaymentService payments,IVnpayGateway gateway,IOptions<VnpayOptions> options,IOptions<PaymentLedgerOptions> ledger):Controller
{
    private bool Enabled=>options.Value.Enabled&&ledger.Value.Enabled&&options.Value.Environment=="Sandbox";
    public async Task<IActionResult> Index(int orderId)
    {
        if(!Enabled)return NotFound();if(!ModelState.IsValid||orderId<=0)return BadRequest();
        ViewData["SandboxDemo"]=payments.SandboxDemoEnabled;
        try{return View(await payments.ReadAsync(User,orderId));}
        catch(UnauthorizedAccessException){return NotFound();}
        catch(Exception ex)when(ex is InvalidOperationException or System.Data.Common.DbException){return StatusCode(503,"Chưa thể xác minh thanh toán VNPAY. Không gửi thêm giao dịch.");}
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Start(int orderId,Guid requestKey)
    {
        if(!Enabled)return NotFound();if(!ModelState.IsValid||orderId<=0)return BadRequest();
        try
        {
            var ip=HttpContext.Connection.RemoteIpAddress?.ToString();
            if(ip==null)return BadRequest();
            var result=await payments.StartAsync(User,orderId,requestKey,ip);return Redirect(result.Url);
        }
        catch(UnauthorizedAccessException){return NotFound();}
        catch(OrderValueException ex){TempData["VnpayError"]=ex.Message;return RedirectToAction(nameof(Index),new{orderId});}
        catch(Exception ex)when(ex is InvalidOperationException or DbUpdateException or System.Data.Common.DbException)
        {return StatusCode(503,"Chưa xác định kết quả tạo yêu cầu. Kiểm tra trạng thái Order trước khi thử lại.");}
    }
    // PAY 2.1.0 IPN is server-to-server GET. Signature verification replaces browser CSRF.
    [AllowAnonymous,HttpGet]
    public async Task<IActionResult> Ipn()
    {
        if(!Enabled)return NotFound();
        try
        {
            var result=await payments.IpnAsync(Request.Query.Select(p=>new KeyValuePair<string,string[]>(p.Key,p.Value.Select(v=>v??"").ToArray())));
            return Json(new{result.RspCode,result.Message});
        }
        catch(Exception ex)when(ex is InvalidOperationException or DbUpdateException or System.Data.Common.DbException)
        {return Json(new{RspCode="99",Message="Unable to process; retry notification"});}
    }
    [AllowAnonymous,HttpGet]
    public async Task<IActionResult> Return()
    {
        if(!Enabled)return NotFound();
        Response.Headers.CacheControl="no-store";
        Response.Headers["Referrer-Policy"]="no-referrer";
        ViewData["SandboxDemo"]=payments.SandboxDemoEnabled;
        try
        {
            var verified=gateway.Verify(Request.Query.Select(p=>new KeyValuePair<string,string[]>(p.Key,p.Value.Select(v=>v??"").ToArray())));
            ViewData["CallbackVerified"]=verified!=null;
            if(verified!=null)
            {
                if(payments.SandboxDemoEnabled)
                    await payments.AcceptSandboxReturnAsync(Request.Query.Select(p=>new KeyValuePair<string,string[]>(p.Key,p.Value.Select(v=>v??"").ToArray())));
                ViewData["QueryTxnRef"]=verified.TxnRef;
                if(User.Identity?.IsAuthenticated==true)
                {
                    try
                    {
                        var state=await payments.ReadReturnAsync(User,verified.TxnRef);
                        ViewData["ReturnState"]=state;
                        if(User.IsInRole("Customer")&&!state.IsDelivery&&!state.Counter&&!state.Received&&state.BookingId>0)
                        {
                            // Navigate only. A browser return never proves failure or unlocks a payment.
                            BookingVnpayNotice.Set(TempData,state.OrderId,state.CanRetry);
                            return RedirectToAction("BookingCheckout","Cart",new{id=state.OrderId});
                        }
                        if(payments.SandboxDemoEnabled&&state.IsDelivery&&state.Received&&state.OrderFullyPaid)
                        {
                            TempData["DeliverySuccess"]="Thanh toán VNPAY Sandbox thành công. Nhà hàng sẽ tiếp nhận và xử lý đơn giao hàng.";
                            return RedirectToAction("Details","Delivery",new{id=state.OrderId});
                        }
                    }
                    catch(UnauthorizedAccessException){ /* No order data for an unrelated browser session. */ }
                }
            }
        }
        catch(InvalidOperationException){ViewData["CallbackVerified"]=false;}
        catch(System.Data.Common.DbException){ViewData["ReturnUnavailable"]=true;}
        catch(DbUpdateException){ViewData["ReturnUnavailable"]=true;}
        // Ordinary Return stays read-only. Explicit Development/Sandbox demo uses its
        // separately labelled signed evidence through the shared settlement service.
        return View();
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> RecoverSandboxReturn(int orderId,string returnUrl)
    {
        if(!Enabled||!payments.SandboxDemoEnabled)return NotFound();
        if(!ModelState.IsValid||orderId<=0)return BadRequest();
        Response.Headers.CacheControl="no-store";Response.Headers["Referrer-Policy"]="no-referrer";
        try
        {
            var state=await payments.RecoverSandboxReturnAsync(User,orderId,returnUrl);
            if(state.Received&&state.OrderFullyPaid)
            {TempData["DeliverySuccess"]="Đã xác minh URL Return gốc: thanh toán VNPAY Sandbox thành công.";return RedirectToAction("Details","Delivery",new{id=orderId});}
            TempData["VnpayError"]=state.CanRetry?"Đã xác minh giao dịch không thành công. Có thể thử lại hoặc hủy đơn khi đủ điều kiện.":"Chưa có kết quả cuối cùng đủ căn cứ. Giữ giao dịch hiện tại, không thanh toán lại hoặc tự đổi trạng thái.";
        }
        catch(UnauthorizedAccessException){return NotFound();}
        catch(OrderValueException ex){TempData["VnpayError"]=ex.Message;}
        catch(Exception ex)when(ex is InvalidOperationException or DbUpdateException or System.Data.Common.DbException)
        {TempData["VnpayError"]="Chưa thể xác minh URL Return; giữ giao dịch hiện tại. Liên hệ nhà hàng, không thanh toán lại.";}
        return RedirectToAction(nameof(Index),new{orderId});
    }
    [AllowAnonymous,HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> ReturnQuery(string txnRef,CancellationToken ct)
    {
        if(!Enabled)return NotFound();if(User.Identity?.IsAuthenticated!=true)return Unauthorized();
        if(!ModelState.IsValid)return BadRequest();
        try{return Json(await payments.QueryReturnAsync(User,txnRef,ct));}
        catch(UnauthorizedAccessException){return NotFound();}
        catch(Exception ex)when(ex is InvalidOperationException or DbUpdateException or System.Data.Common.DbException)
        {return StatusCode(503,"Đang kiểm tra kết quả thanh toán. Vui lòng liên hệ nhà hàng và chưa thanh toán thêm.");}
    }
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> Query(string txnRef,CancellationToken ct)
    {
        if(!Enabled)return NotFound();if(!ModelState.IsValid)return BadRequest();
        try{return Json(await payments.QueryAsync(User,txnRef,ct));}
        catch(UnauthorizedAccessException){return NotFound();}
        catch(Exception ex)when(ex is InvalidOperationException or DbUpdateException or System.Data.Common.DbException)
        {return StatusCode(503,"Chưa thể xác minh dữ liệu thanh toán. Không tạo giao dịch mới.");}
    }
}
