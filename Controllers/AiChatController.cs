using KD_Restaurant.Services.Ai;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Controllers;

[Authorize(Roles="Customer"),Route("AiChat"),ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class AiChatController(AiChatService chat,ILogger<AiChatController> logger,AiActionService? actions=null):Controller
{
    private async Task<IActionResult> Safe(Func<Task<object>> work)
    {
        try{return Json(await work());}
        catch(UnauthorizedAccessException){return NotFound(new{message="Không tìm thấy hội thoại của bạn hoặc tài khoản không còn quyền truy cập."});}
        catch(AiUnavailable ex)
        {
            logger.LogWarning("AI request not completed. Code={Code}; HttpStatus={HttpStatus}; TraceId={TraceId}",ex.Code,ex.HttpStatus,HttpContext.TraceIdentifier);
            return StatusCode(ex.HttpStatus,new{message=ex.Message,code=ex.Code,traceId=HttpContext.TraceIdentifier});
        }
        catch(KD_Restaurant.Utilities.OrderValueException ex){return Conflict(new{message=ex.Message,code="ACTION_VALIDATION"});}
        catch(Exception ex)when(ex is DbUpdateException or System.Data.Common.DbException)
        {
            var number=(ex as Microsoft.Data.SqlClient.SqlException??ex.InnerException as Microsoft.Data.SqlClient.SqlException)?.Number;
            logger.LogError("AI history failure. Type={ErrorType}, SqlNumber={SqlNumber}, TraceId={TraceId}",ex.GetType().Name,number,HttpContext.TraceIdentifier);
            return StatusCode(503,new{message="Chưa thể lưu/đọc lịch sử AI. Vui lòng tải lại; không có đơn hàng nào được tạo."});
        }
        catch(OperationCanceledException){return StatusCode(408,new{message="Yêu cầu tư vấn đã dừng. Vui lòng thử lại."});}
        catch(Exception ex)
        {
            logger.LogError("AI endpoint failure. Type={ErrorType}, TraceId={TraceId}",ex.GetType().Name,HttpContext.TraceIdentifier);
            return StatusCode(500,new{message="Trợ lý gặp lỗi xử lý. Vui lòng thử lại và cung cấp mã hỗ trợ "+HttpContext.TraceIdentifier+" cho quản trị."});
        }
    }
    [HttpGet("Conversations")]
    public Task<IActionResult> Conversations(CancellationToken ct)=>Safe(()=>chat.ListAsync(User,ct));
    [HttpGet("History")]
    public Task<IActionResult> History(Guid id,CancellationToken ct)=>Safe(()=>chat.HistoryAsync(User,id,ct));
    [HttpGet("Catalog")]
    public Task<IActionResult> Catalog(CancellationToken ct)=>Safe(()=>chat.FiltersAsync(User,ct));
    [HttpGet("Actions")]
    public Task<IActionResult> Actions(Guid id,CancellationToken ct)=>Safe(async()=>await (actions??throw new AiUnavailable("Đề xuất AI chưa sẵn sàng.")).ListAsync(User,id,HttpContext.Session,ct));
    [HttpPost("ConfirmAction"),ValidateAntiForgeryToken,RequestSizeLimit(2048)]
    public Task<IActionResult> ConfirmAction([FromBody]AiActionCommand command,CancellationToken ct)=>Action(command,false,ct);
    [HttpPost("CancelAction"),ValidateAntiForgeryToken,RequestSizeLimit(2048)]
    public Task<IActionResult> CancelAction([FromBody]AiActionCommand command,CancellationToken ct)=>Action(command,true,ct);
    private Task<IActionResult> Action(AiActionCommand command,bool cancel,CancellationToken ct)=>Safe(async()=>
    {
        if(command==null||command.Id==Guid.Empty||command.RequestId==Guid.Empty||string.IsNullOrWhiteSpace(command.Version)||!ModelState.IsValid)throw new AiUnavailable("Thiếu thông tin xác nhận.");
        var result=await (actions??throw new AiUnavailable("Đề xuất AI chưa sẵn sàng.")).ConfirmAsync(User,command,HttpContext.Session,cancel,ct);
        var cart=KD_Restaurant.Extensions.SessionExtensions.GetObjectFromJson<List<KD_Restaurant.Models.CartItem>>(HttpContext.Session,"Cart")??[];
        return new{action=result,cartCount=cart.Sum(c=>c.Quantity)};
    });
    [HttpPost("New"),ValidateAntiForgeryToken,RequestSizeLimit(1024)]
    public Task<IActionResult> New(CancellationToken ct)=>Safe(async()=>new{id=await chat.CreateAsync(User,ct)});
    [HttpPost("Archive"),ValidateAntiForgeryToken,RequestSizeLimit(1024)]
    public Task<IActionResult> Archive(Guid id,CancellationToken ct)=>Safe(async()=>{await chat.ArchiveAsync(User,id,ct);return new{ok=true};});
    [HttpPost("Send"),ValidateAntiForgeryToken,RequestSizeLimit(16384)]
    public Task<IActionResult> Send([FromBody]AiChatRequest request,CancellationToken ct)
    {
        if(request is null||!ModelState.IsValid)return Task.FromResult<IActionResult>(BadRequest(new{message="Nội dung tối đa 2.000 ký tự; kiểm tra ngân sách, số người và ngày giờ."}));
        return Safe(async()=>await chat.SendAsync(User,request,ct));
    }
}
