using System;
using System.Collections.Generic;
using System.Linq;
using KD_Restaurant.Services;
using System.Threading.Tasks;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize]
    [PermissionAuthorize(PermissionKeys.OrderManagement)]
    public class BookController : Controller
    {
        private readonly KDContext _context;
        private int? _servingTableStatusId;

        public BookController(KDContext context)
        {
            _context = context;
        }

        public async Task<IActionResult> Index(int? highlightBookingId = null, int page = 1, string? search = null, int? branchId = null)
        {
            var configuration = HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            var readableBranches = BookingBranchAccess.ReadableBranches(_context, configuration, User, PermissionKeys.OrderManagement);
            if (!await readableBranches.AnyAsync()) return Forbid();
            if (branchId.HasValue && !await readableBranches.AnyAsync(b => b.IdBranch == branchId)) return Forbid();
            var servingStatusId = await _context.tblBooking_status
                .Where(s => s.isActive && (s.StatusName ?? string.Empty).ToLower().Contains("phục vụ"))
                .Select(s => (int?)s.IdStatus)
                .FirstOrDefaultAsync();

            const int PendingStatusId = 1;
            var activeServingStatusId = servingStatusId ?? 2;

            var bookingsQuery = _context.tblBooking
                .Include(b => b.Customer)
                .Include(b => b.Table)
                .Include(b => b.Status)
                .Include(b => b.tblOrder)
                    .ThenInclude(o => o.tblOrder_detail)
                        .ThenInclude(d => d.MenuItem)
                .Include(b => b.tblOrder)
                    .ThenInclude(o => o.Cancellations)
                        .ThenInclude(c => c.CancelledByUser)
                .Where(b => b.isActive && readableBranches.Any(branch => branch.IdBranch == b.IdBranch))
                .Where(b =>
                    b.tblOrder.Any(o => o.PaymentTime == null) ||
                    !b.IdStatus.HasValue ||
                    b.IdStatus == PendingStatusId ||
                    b.IdStatus == activeServingStatusId);

            IQueryable<tblBooking> filtered = bookingsQuery;
            if (branchId.HasValue) filtered = filtered.Where(b => b.IdBranch == branchId);
            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim(); int.TryParse(search.TrimStart('#'), out var id);
                filtered = filtered.Where(b => b.IdBooking == id || b.tblOrder.Any(o => o.IdOrder == id) ||
                    (b.Customer != null && b.Customer.FullName != null && b.Customer.FullName.Contains(search)));
            }
            var total = await filtered.CountAsync(); var pages = Math.Max(1,(total+19)/20); page=Math.Clamp(page,1,pages);
            var bookings = await filtered.OrderBy(b => b.BookingDate).ThenBy(b => b.IdBooking).Skip((page-1)*20).Take(20).ToListAsync();
            var readCards = await BookingReadModels.OrdersAsync(_context, HttpContext.RequestServices.GetRequiredService<MomoSettlementService>(), bookings);

            var orders = bookings
                .Select(b =>
                {
                    var currentOrder = b.tblOrder.Count == 1 ? b.tblOrder.Single() : null;
                    var summary = OrderSummaryHelper.FromBooking(b, currentOrder);
                    if (currentOrder != null && readCards.SingleOrDefault(c => c.Id == currentOrder.IdOrder) is { } verified)
                    {
                        summary.StatusKey = verified.Readiness == OrderReadiness.Paid ? "paid" : verified.Readiness == OrderReadiness.Voided ? "cancelled" :
                            verified.Readiness == OrderReadiness.Unknown ? "review" : "pending";
                        summary.StatusName = BookingReadModels.State(b) + " · " + verified.StateLabel;
                        summary.CanCheckout = verified.Readiness == OrderReadiness.Open && verified.Items.Count > 0;
                    }
                    else summary.StatusName = BookingReadModels.State(b) + (b.tblOrder.Count == 0 ? " · Chưa đặt món" : " · Nhiều Order riêng biệt");
                    summary.HasAmbiguousOrders = b.tblOrder.Count > 1;
                    if (summary.HasAmbiguousOrders)
                    {
                        summary.CanCheckout = false;
                        summary.AvailableOrderIds = b.tblOrder.Select(o => o.IdOrder).OrderBy(id => id).ToArray();
                    }
                    var lastActivity = currentOrder?.OrderDate ?? b.BookingDate;
                    return new
                    {
                        Summary = summary,
                        LastActivity = lastActivity
                    };
                })
                .OrderByDescending(x => x.LastActivity)
                .Select(x => x.Summary)
                .ToList();

            var model = new CurrentOrderListViewModel
            {
                Page = page, TotalPages = pages, SearchTerm = search, SelectedBranchId = branchId,
                Orders = orders,
                HighlightBookingId = highlightBookingId,
                Branches = await readableBranches.OrderBy(b => b.BranchName)
                    .Select(b => new SelectOption { Id = b.IdBranch,
                        Name = string.IsNullOrWhiteSpace(b.BranchName) ? $"Chi nhánh #{b.IdBranch}" : b.BranchName! })
                    .ToListAsync(),
                CanOpenBookingPages = await BookingBranchAccess.ReadableBranches(_context, configuration, User,
                    PermissionKeys.BookingManagement).AnyAsync()
            };

            return View(model);
        }

        [HttpGet]
        public async Task<IActionResult> History(string tab = "all", string? search = null, int page = 1)
        {
            if (!ModelState.IsValid || tab is not ("all" or "pending" or "paid" or "cancelled")) return BadRequest();
            var branches = BookingBranchAccess.ReadableBranches(_context,
                HttpContext.RequestServices.GetRequiredService<IConfiguration>(), User, PermissionKeys.OrderManagement);
            if (!await branches.AnyAsync()) return Forbid();
            var query = BookingBranchAccess.ReadableBookingHistory(_context, branches).AsNoTracking();
            // Legacy tab values select candidates only. The cards below always verify actual
            // financial evidence, never infer Paid from Finished/PaymentTime alone.
            if (tab == "paid") query = query.Where(b => b.tblOrder.Any(o => o.PaymentTime != null));
            if (tab == "pending") query = query.Where(b => b.tblOrder.Any(o => o.PaymentTime == null && o.VoidedAtUtc == null));
            if (tab == "cancelled") query = query.Where(b => !b.isActive && b.IdStatus == 3);
            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim(); int.TryParse(search.TrimStart('#'), out var id);
                query = query.Where(b => b.IdBooking == id || b.tblOrder.Any(o => o.IdOrder == id) ||
                    (b.Customer != null && ((b.Customer.FullName != null && b.Customer.FullName.Contains(search)) ||
                    (b.Customer.PhoneNumber != null && b.Customer.PhoneNumber.Contains(search)))));
            }
            var count = await query.CountAsync(); var pages = Math.Max(1, (count + 9) / 10); page = Math.Clamp(page, 1, pages);
            var bookings = await query.Include(b => b.Branch).Include(b => b.Table).OrderByDescending(b => b.BookingDate)
                .ThenByDescending(b => b.IdBooking).Skip((page - 1) * 10).Take(10).ToListAsync();
            var cards = await BookingReadModels.OrdersAsync(_context, HttpContext.RequestServices.GetRequiredService<MomoSettlementService>(), bookings);
            return View("InvoiceHistory", new CustomerBookingHistoryViewModel { Filter = tab, Search = search, Page = page, TotalPages = pages,
                Bookings = bookings.Select(b => new CustomerBookingReadViewModel { Id = b.IdBooking, Date = b.BookingDate, Time = b.TimeSlot,
                    Branch = b.Branch?.BranchName, Status = BookingReadModels.State(b), Orders = cards.Where(o => o.BookingId == b.IdBooking).ToList() }).ToList() });
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateWalkIn(WalkInCreateRequest request)
        {
            if (!ModelState.IsValid)
            {
                var error = ModelState.Values.SelectMany(v => v.Errors).FirstOrDefault()?.ErrorMessage
                            ?? "Thông tin không hợp lệ.";
                return Json(new { success = false, message = error });
            }

            await using var transaction = await PaymentTransaction.BeginAsync(_context);
            var branch = await _context.tblBranch
                .FirstOrDefaultAsync(b => b.IdBranch == request.BranchId && b.IsActive);

            if (branch == null)
            {
                return Json(new { success = false, message = "Chi nhánh không hợp lệ." });
            }

            if (await BookingBranchAccess.GetAuthorizedUserIdAsync(_context,
                HttpContext.RequestServices.GetRequiredService<IConfiguration>(), User, branch,
                BookingBranchOperation.WalkIn) is not int userId)
                return StatusCode(403, new { success = false, message = "Bạn không có quyền tạo đơn tại chi nhánh này." });

            var now = BookingSchedule.VietnamNow;
            var normalizedSlot = now.ToString("HH:mm");

            tblCustomer? customer = null;
            if (!string.IsNullOrWhiteSpace(request.CustomerPhone))
            {
                customer = await _context.tblCustomer
                    .FirstOrDefaultAsync(c => c.PhoneNumber == request.CustomerPhone);
            }

            if (customer == null && (!string.IsNullOrWhiteSpace(request.CustomerName) || !string.IsNullOrWhiteSpace(request.CustomerPhone)))
            {
                customer = new tblCustomer
                {
                    FullName = string.IsNullOrWhiteSpace(request.CustomerName) ? "Khách vãng lai" : request.CustomerName,
                    PhoneNumber = request.CustomerPhone,
                    IsActive = true
                };
                _context.tblCustomer.Add(customer);
            }

            tblTable? table = null;
            if (request.TableId.HasValue)
            {
                await PaymentTransaction.LockTableAsync(_context, request.TableId.Value);
                table = await _context.tblTables
                    .Include(t => t.Area)
                    .FirstOrDefaultAsync(t => t.IdTable == request.TableId.Value && t.isActive);

                if (table == null || table.Area?.IdBranch != branch.IdBranch)
                {
                    return Json(new { success = false, message = "Bàn phục vụ phải đang hoạt động và thuộc đúng chi nhánh." });
                }

                var available = await TableAvailability.AvailableAsync(_context,table.IdTable,now.Date,normalizedSlot,null,true,branch.IdBranch,request.Guests) &&
                    !await _context.tblBooking.AnyAsync(b => b.IdTable == table.IdTable && b.isActive && b.IdStatus == 2);
                if (!available)
                {
                    return Json(new { success = false, message = "Bàn đang được sử dụng trong thời gian này." });
                }
            }

            var booking = new tblBooking
            {
                BookingDate = now.Date,
                TimeSlot = normalizedSlot,
                NumberGuests = request.Guests,
                Note = string.IsNullOrWhiteSpace(request.Note) ? "Khách vãng lai" : request.Note,
                isActive = true,
                IdStatus = 2,
                IdBranch = branch.IdBranch,
                ServiceStartedAtUtc = DateTime.UtcNow
            };

            if (customer != null) booking.Customer = customer;
            if (table != null)
            {
                if (await GetServingTableStatusIdAsync() is not int servingTableStatus)
                    return Conflict(new { success = false, message = "Chưa xác định được trạng thái bàn đang phục vụ. Vui lòng kiểm tra cấu hình." });
                booking.Table = table;
                table.IdStatus = servingTableStatus;
            }
            _context.tblBooking.Add(booking);

            try
            {
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex);
                return Json(new { success = false, message = "Không thể tạo hoá đơn trực tiếp." });
            }

            return Json(new
            {
                success = true,
                redirectUrl = Url.Action("CurrentOrder", "Bookings", new { area = "Admin", bookingId = booking.IdBooking })
            });
        }

        private async Task<int?> GetServingTableStatusIdAsync()
        {
            if (_servingTableStatusId.HasValue)
            {
                return _servingTableStatusId;
            }

            var servingId = await _context.tblTable_status
                .Where(s => s.isActive && (s.StatusName ?? string.Empty).ToLower().Contains("phục vụ"))
                .Select(s => (int?)s.IdStatus)
                .FirstOrDefaultAsync();

            _servingTableStatusId = servingId;
            return _servingTableStatusId;
        }

        private Task<bool> IsTableAvailableAsync(int tableId, DateTime date, string timeSlot, int? ignoreBookingId)
            => TableAvailability.AvailableAsync(_context,tableId,date,timeSlot,ignoreBookingId,true);

    }
}
