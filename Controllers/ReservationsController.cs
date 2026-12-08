using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Controllers;

[Authorize]
public sealed class ReservationsController(KDContext db, MomoSettlementService settlement) : Controller
{
    public async Task<IActionResult> Index(string filter = "all", string? search = null, int page = 1)
    {
        if (!ModelState.IsValid) return BadRequest();
        if (filter is not ("all" or "ongoing" or "finished" or "cancelled")) return BadRequest();
        var query = BookingAccess.Own(db, User).Where(b=>b.CheckoutCompleted).AsNoTracking();
        query = filter switch { "ongoing" => query.Where(b => b.isActive && (b.IdStatus == 1 || b.IdStatus == 2)),
            "finished" => query.Where(b => !b.isActive && b.IdStatus == 4), "cancelled" => query.Where(b => !b.isActive && b.IdStatus == 3), _ => query };
        if (!string.IsNullOrWhiteSpace(search))
        {
            if (!int.TryParse(search.Trim().TrimStart('#'), out var id)) query = query.Where(b => false);
            else query = query.Where(b => b.IdBooking == id || b.tblOrder.Any(o => o.IdOrder == id && o.IdCustomer == b.IdCustomer));
        }
        var count = await query.CountAsync(); var pages = Math.Max(1, (count + 9) / 10); page = Math.Clamp(page, 1, pages);
        var items = await query.OrderByDescending(b => b.BookingDate).ThenByDescending(b => b.IdBooking).Skip((page - 1) * 10).Take(10)
            .Select(b => new CustomerBookingReadViewModel { Id = b.IdBooking, Branch = b.Branch.BranchName, Table = b.Table == null ? null : b.Table.TableName,
                Date = b.BookingDate, Time = b.TimeSlot, Guests = b.NumberGuests, Status = b.IdStatus == 1 && b.isActive ? "Chờ khách / xác nhận" :
                    b.IdStatus == 2 && b.isActive ? "Đang phục vụ" : b.IdStatus == 3 && !b.isActive ? "Đã hủy" : b.IdStatus == 4 && !b.isActive ? "Đã hoàn thành" : "Chưa xác minh",
                OrderCount = b.tblOrder.Count(o => o.IdCustomer == b.IdCustomer),
                HasInconsistentOrders = b.tblOrder.Any(o => o.IdCustomer != b.IdCustomer) }).ToListAsync();
        var ids=items.Select(x=>x.Id).ToArray();
        var bookings=await BookingAccess.Own(db,User).AsNoTracking().Include(b=>b.Branch).Where(b=>ids.Contains(b.IdBooking)).ToListAsync();
        var cards=await BookingReadModels.OrdersAsync(db,settlement,bookings);
        foreach(var item in items){item.Orders=cards.Where(o=>o.BookingId==item.Id).ToList();await DecorateAsync(item,bookings.Single(b=>b.IdBooking==item.Id));}
        return View(new CustomerBookingHistoryViewModel { Bookings = items, Filter = filter, Search = search, Page = page, TotalPages = pages });
    }
    public async Task<IActionResult> Details(int id, int? orderId = null)
    {
        if (!ModelState.IsValid) return BadRequest();
        var booking = await BookingAccess.Own(db, User).Where(b=>b.CheckoutCompleted).AsNoTracking().Include(b => b.Branch).Include(b => b.Table).SingleOrDefaultAsync(b => b.IdBooking == id);
        if (booking == null) return NotFound();
        if (orderId.HasValue && !await db.tblOrder.AnyAsync(o => o.IdOrder == orderId && o.IdBooking == id && o.IdCustomer == booking.IdCustomer)) return NotFound();
        var orders = await BookingReadModels.OrdersAsync(db, settlement, [booking]);
        var model = new CustomerBookingReadViewModel { Id = id, Branch = booking.Branch?.BranchName, Table = booking.Table?.TableName, Date = booking.BookingDate,
            Time = booking.TimeSlot, Guests = booking.NumberGuests, Status = BookingReadModels.State(booking), Orders = orders, OrderCount = orders.Count,
            HasInconsistentOrders = await db.tblOrder.AnyAsync(o => o.IdBooking == id && o.IdCustomer != booking.IdCustomer) };
        await DecorateAsync(model,booking);return View(model);
    }
    private async Task DecorateAsync(CustomerBookingReadViewModel model,tblBooking booking)
    {
        var service=HttpContext.RequestServices.GetRequiredService<BookingSelfCancellationService>();
        var decision=await service.EvaluateAsync(booking);
        model.SelfCancelCode=decision.Code;model.SelfCancelMessage=decision.Message;model.CanSelfCancel=decision.Allowed;
        model.PaymentLabel=model.Orders.Any(o=>o.Readiness is OrderReadiness.PaymentReceived or OrderReadiness.NeedsReview)?"Có khoản đã nhận hoặc cần nhà hàng kiểm tra":
            model.Orders.Any(o=>o.Payments.Any(p=>p.State==MomoPaymentState.Pending))?"Có giao dịch chờ xác nhận":
            model.Orders.Any(o=>o.Readiness==OrderReadiness.Paid)?"Có đơn đã thanh toán hợp lệ":"Chưa có thanh toán được xác minh";
        var confirmed=await db.BookingConfirmations.AnyAsync(c=>c.BookingId==booking.IdBooking);
        model.ConfirmationLabel=decision.Code=="EVIDENCE_INCONSISTENT"?"Chứng từ xác nhận cần kiểm tra":
            confirmed?"Có chứng từ xác nhận xếp bàn":booking.IdTable.HasValue?"Có thông tin bàn, chưa xác minh chứng từ xác nhận":"Chưa có xác nhận xếp bàn";
        var states=await db.BookingRefundRequests.Where(r=>r.BookingId==booking.IdBooking).Select(r=>r.Status).ToListAsync();
        model.RefundLabel=states.Count==0?"Chưa cần hoàn tiền":states.Any(s=>s==RefundDemoState.PendingDemo)?"Chờ xử lý hoàn tiền (Demo)":
            states.All(s=>s==RefundDemoState.ProcessedDemo)?"Đã xử lý theo quy trình demo — không xác nhận chuyển tiền ngân hàng":"Yêu cầu hoàn tiền demo cần nhà hàng giải thích";
    }
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id,[FromServices]BookingSelfCancellationService service)
    {
        if(!ModelState.IsValid||id<=0)return BadRequest();
        try
        {
            var refund=await service.CancelAsync(User,id);
            TempData["BookingCancellationMessage"]=refund?
                "Đặt bàn đã được hủy thành công. Hệ thống đã ghi nhận yêu cầu hoàn tiền demo. Việc ghi nhận này không đồng nghĩa với tiền đã chuyển hoàn về tài khoản ngân hàng.":
                "Đặt bàn đã được hủy thành công. Giao dịch thanh toán chưa được xác nhận thành công nên hệ thống không tạo yêu cầu hoàn tiền.";
            return RedirectToAction(nameof(Details),new{id});
        }
        catch(UnauthorizedAccessException){return NotFound();}
        catch(BookingSelfCancelDeniedException ex){Response.Headers["X-Booking-SelfCancel-Code"]=ex.Code;return Conflict(ex.Message);}
        catch(InvalidOperationException ex){return Conflict(ex.Message);}
        catch(DbUpdateException){return Conflict("Trạng thái vừa thay đổi. Vui lòng tải lại đặt bàn trước khi tiếp tục.");}
    }
}
