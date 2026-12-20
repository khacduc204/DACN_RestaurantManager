using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using KD_Restaurant.Services;

namespace KD_Restaurant.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize]
    [PermissionAuthorize(PermissionKeys.BookingManagement)]
    public class BookingsController : Controller
    {
        private readonly KDContext _context;
        private readonly ILogger<BookingsController> _logger;
        private readonly IBookingNotificationService _bookingNotificationService;
        private readonly MomoSettlementService _settlement;
        private int? _reservedTableStatusId;
        private int? _availableTableStatusId;
        private int? _servingTableStatusId;
        private int? _servingBookingStatusId;

        public BookingsController(KDContext context, ILogger<BookingsController> logger, IBookingNotificationService bookingNotificationService, MomoSettlementService settlement)
        {
            _context = context;
            _logger = logger;
            _bookingNotificationService = bookingNotificationService;
            _settlement = settlement;
        }

        private IQueryable<tblBranch> ReadableBranches() => BookingBranchAccess.ReadableBranches(_context,
            HttpContext.RequestServices.GetRequiredService<IConfiguration>(), User, PermissionKeys.BookingManagement);

        private Task<bool> CanEditBookingsAsync() =>
            new AccessControl(_context, HttpContext.RequestServices.GetRequiredService<IConfiguration>())
                .RouteAsync(User, "Bookings", "Edit");

        private IQueryable<tblBooking> EditScope() =>
            BookingBranchAccess.ReadableBookingHistory(_context, ReadableBranches());

        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            if (!await CanEditBookingsAsync()) return Forbid();
            var scope = EditScope().Where(b => b.IdBooking == id);
            var booking = await scope.AsNoTracking().Include(b => b.Branch).Include(b => b.Table).SingleOrDefaultAsync();
            if (booking == null) return NotFound();
            if (!(await StaffBookingEdit.EligibleAsync(_context, scope)).Contains(id))
                return EditNotice(id, "StaffEdit.Locked");
            return await EditFormAsync(booking, new CustomerBookingEditInput
            {
                Date = booking.BookingDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                Slot = BookingSchedule.Appointment(booking.BookingDate, booking.TimeSlot)?.ToString("HH:mm"),
                Guests = booking.NumberGuests, Note = booking.Note, Version = StaffBookingEdit.Version(booking)
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit([FromRoute] int id, [FromForm] CustomerBookingEditInput input)
        {
            if (id <= 0) return BadRequest();
            try
            {
                await using var tx = await PaymentTransaction.BeginAsync(_context);
                if (!await CanEditBookingsAsync()) return Forbid();
                await PaymentTransaction.LockBookingAsync(_context, id);
                await PaymentTransaction.LockBookingOrdersAsync(_context, id);
                var scope = EditScope().Where(b => b.IdBooking == id);
                var booking = await scope.Include(b => b.Branch).Include(b => b.Table).SingleOrDefaultAsync();
                if (booking == null) return NotFound();
                if (!(await StaffBookingEdit.EligibleAsync(_context, scope)).Contains(id))
                    return EditNotice(id, "StaffEdit.Locked");
                if (StaffBookingEdit.Version(booking) != input.Version)
                    return EditNotice(id, "Reservation.EditStale");
                var error = ModelState.IsValid ? await StaffBookingEdit.ApplyAsync(_context, booking, input) : "Reservation.EditInvalid";
                if (error != null) return await EditFormAsync(booking, input, error);
                var notify = await HasAssignmentEmailAsync(id);
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                return EditNotice(id, notify ? "StaffEdit.SavedEmail" : "Reservation.EditSaved");
            }
            catch (DbUpdateConcurrencyException) { return EditNotice(id, "Reservation.EditStale"); }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 1205)
            { return EditNotice(id, "Reservation.EditStale"); }
            catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 1205 })
            { return EditNotice(id, "Reservation.EditStale"); }
        }

        private Task<bool> HasAssignmentEmailAsync(int id) => _context.BookingEmailOutbox
            .AnyAsync(e => e.BookingId == id && e.EventType == BookingEmailEvent.AssignedConfirmation);

        private async Task<IActionResult> EditFormAsync(tblBooking booking, CustomerBookingEditInput input, string? error = null)
        {
            ViewData["Booking"] = booking;
            ViewData["EditError"] = error;
            ViewData["HasAssignmentEmail"] = await HasAssignmentEmailAsync(booking.IdBooking);
            return View("Edit", input);
        }

        private IActionResult EditNotice(int id, string key)
        {
            TempData[$"StaffEdit:{id}"] = key;
            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CancelInternalTestOrder3043(int orderId, int bookingId, string? confirmation)
        {
            if (!ModelState.IsValid) return BadRequest();
            var configuration = HttpContext.RequestServices.GetRequiredService<IConfiguration>();
            var access = new AccessControl(_context, configuration);
            var actor = await access.CurrentAsync(User);
            if (actor?.IdUser != InternalTestOrder3043Cancellation.ActorId || !access.IsSuperAdmin(actor)) return Forbid();
            if (orderId != 3043 || bookingId != 3053 || confirmation != InternalTestOrder3043Cancellation.Confirmation)
                return BadRequest("Cần xác nhận chính xác Order 3043 / Booking 3053.");
            try
            {
                await new InternalTestOrder3043Cancellation(_context, configuration).CancelAsync(actor.IdUser, orderId, bookingId, confirmation);
                return RedirectToAction(nameof(Details), new { id = bookingId, orderId });
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning("Không hủy đơn thử nghiệm 3043: {Reason}", ex.Message);
                return Conflict("Điều kiện ngoại lệ không còn phù hợp. Không thực hiện thay đổi; cần kiểm tra trạng thái hiện tại.");
            }
        }

        private IQueryable<tblBooking> ReadableBookings(IQueryable<tblBranch> branches) =>
            _context.tblBooking.Where(b => b.CheckoutCompleted && branches.Any(branch => branch.IdBranch == b.IdBranch));

        public async Task<IActionResult> Index(DateTime? date = null, int? branchId = null, int? statusId = null, string view = "work", string? search = null, int page = 1)
        {
            if (!ModelState.IsValid || !BookingOperations.Filters.ContainsKey(view)) return BadRequest();
            var now = BookingSchedule.VietnamNow;
            var targetDate = (date ?? now).Date;

            var readableBranches = ReadableBranches();
            if (!await readableBranches.AnyAsync(b => !branchId.HasValue || b.IdBranch == branchId)) return Forbid();
            var readableBookings = ReadableBookings(readableBranches);
            var scoped = readableBookings.Where(b => !branchId.HasValue || b.IdBranch == branchId);
            var kpis = new Dictionary<string, int>();
            foreach (var key in new[] { "today", "waiting", "upcoming", "serving", "overdue", "finished" })
                kpis[key] = await BookingOperations.Filter(scoped, key, now).CountAsync();
            var filtered = BookingOperations.Filter(scoped, view, now);
            if (date.HasValue) filtered = filtered.Where(b => b.BookingDate >= targetDate && b.BookingDate < targetDate.AddDays(1));
            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                int.TryParse(search.TrimStart('#'), out var searchId);
                filtered = filtered.Where(b => b.IdBooking == searchId || (b.Customer != null &&
                    ((b.Customer.FullName != null && b.Customer.FullName.Contains(search)) || (b.Customer.PhoneNumber != null && b.Customer.PhoneNumber.Contains(search)))));
            }
            IQueryable<tblBooking> bookingQuery = filtered
                .Include(b => b.Customer)
                .Include(b => b.Branch)
                .Include(b => b.Table)
                    .ThenInclude(t => t!.Type)
                .Include(b => b.Status);

            var servingStatusId = await GetServingBookingStatusIdAsync();

            if (branchId.HasValue)
            {
                bookingQuery = bookingQuery.Where(b => b.IdBranch == branchId);
            }

            if (statusId.HasValue)
            {
                bookingQuery = bookingQuery.Where(b => b.IdStatus == statusId);
            }

            var totalCount = await bookingQuery.CountAsync();
            var totalPages = Math.Max(1, (totalCount + 19) / 20);
            page = Math.Clamp(page, 1, totalPages);
            var bookings = await BookingOperations.Prioritize(bookingQuery, now)
                .ThenBy(b => b.BookingDate)
                .ThenBy(b => b.TimeSlot)
                .ThenBy(b => b.Customer.FullName)
                .ThenBy(b => b.IdBooking).Skip((page - 1) * 20).Take(20)
                .ToListAsync();
            var allOrderCards = await BookingReadModels.OrdersAsync(_context, _settlement, bookings);

            var bookingIds = bookings.Select(b => b.IdBooking).ToList();
            if (bookingIds.Count > 0 && await CanEditBookingsAsync())
                ViewData["EditableBookings"] = await StaffBookingEdit.EligibleAsync(_context,
                    EditScope().Where(b => bookingIds.Contains(b.IdBooking)));
            var bookingOrders = await BuildBookingOrderIdsAsync(bookingIds);
            var orderItemsLookup = await BuildOrderLookupAsync(bookingOrders.Values.Where(ids => ids.Count == 1).Select(ids => ids[0]).ToList());
            var voidCounts = await _context.tblOrder.AsNoTracking()
                .Where(o => o.IdBooking.HasValue && bookingIds.Contains(o.IdBooking.Value) && o.VoidedAtUtc.HasValue)
                .GroupBy(o => o.IdBooking!.Value).Select(g => new { BookingId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.BookingId, g => g.Count);
            var cancellableBookings = new HashSet<int>();
            var cancelBranches = new Dictionary<int, bool>();
            foreach (var booking in bookings.Where(b => BookingOrderGuards.GetBookingLifecycle(b) == BookingLifecycle.Reserved &&
                !b.ServiceStartedAtUtc.HasValue && !b.ServiceEndedAtUtc.HasValue && b.PrePayment.GetValueOrDefault() == 0))
            {
                if (booking.IdBranch is not int branch || !await HasCancelAccessAsync(booking, branch)) continue;
                if ((BookingCancellationPolicy.CanRequest(booking, false, now) || BookingCancellationPolicy.CanRequest(booking, true, now, HttpContext.RequestServices.GetRequiredService<IConfiguration>())) &&
                    allOrderCards.Where(o => o.BookingId == booking.IdBooking).All(o => o.Readiness is OrderReadiness.Open or OrderReadiness.Paid or OrderReadiness.Voided) &&
                    !allOrderCards.Any(o=>o.BookingId==booking.IdBooking && o.Readiness==OrderReadiness.Paid &&
                        o.Method is BookingFinancialEvidence.Cash or "Điểm thành viên") &&
                    await BookingCancellationPolicy.FinanciallyAllowedAsync(_context, booking.IdBooking))
                    cancellableBookings.Add(booking.IdBooking);
            }

            async Task<bool> HasCancelAccessAsync(tblBooking booking, int branch)
            {
                if (!cancelBranches.TryGetValue(branch, out var allowed))
                    cancelBranches[branch] = allowed = await GetBranchActorAsync(booking.Branch, BookingBranchOperation.Cancel) != null;
                return allowed;
            }

            var bookingCards = bookings.Select(b =>
            {
                var statusId = b.IdStatus ?? 1;
                var statusName = BookingOrderGuards.GetBookingLifecycle(b) == BookingLifecycle.Unknown
                    ? "Chưa xác minh" : BookingReadModels.State(b);
                var badgeClass = BookingStatusHelper.GetBadgeClass(statusName);
                var statusKey = BookingOrderGuards.GetBookingLifecycle(b) == BookingLifecycle.Unknown ? "unknown" : BookingStatusHelper.GetStatusKey(statusId);

                return new BookingCardViewModel
                {
                    OrderId = bookingOrders.TryGetValue(b.IdBooking, out var ids) && ids.Count == 1 ? ids[0] : null,
                    HasAmbiguousOrders = ids?.Count > 1,
                    AvailableOrderIds = ids ?? new List<int>(),
                    HasDataIssue = ids?.Count != allOrderCards.Count(o => o.BookingId == b.IdBooking) && ids?.Count > 0,
                    CanCancel = cancellableBookings.Contains(b.IdBooking),
                    CanReviewNoShow = b.IdBranch is int branchIdForReview && cancelBranches.GetValueOrDefault(branchIdForReview) &&
                        BookingCancellationPolicy.CanRequest(b, true, now, HttpContext.RequestServices.GetRequiredService<IConfiguration>()),
                    Id = b.IdBooking,
                    Orders = allOrderCards.Where(o => o.BookingId == b.IdBooking).ToList(),
                    IsOverdue = BookingOrderGuards.GetBookingLifecycle(b) == BookingLifecycle.Reserved && !b.ServiceStartedAtUtc.HasValue &&
                        (b.BookingDate.Date < now.Date || (BookingSchedule.Appointment(b.BookingDate, b.TimeSlot) is DateTime appointment && appointment < now)),
                    CustomerName = b.Customer?.FullName ?? "Khách lẻ",
                    CustomerPhone = b.Customer?.PhoneNumber ?? string.Empty,
                    BranchId = b.IdBranch,
                    BranchName = b.Branch?.BranchName,
                    TableName = b.Table?.TableName,
                    TableId = b.IdTable,
                    BookingDate = b.BookingDate,
                    TimeSlot = b.TimeSlot ?? string.Empty,
                    Guests = b.NumberGuests,
                    Note = b.Note,
                    StatusId = b.IdStatus,
                    StatusName = statusName,
                    StatusBadgeClass = badgeClass,
                    StatusKey = statusKey,
                    HasOrder = ids?.Count == 1 && orderItemsLookup.ContainsKey(ids[0]),
                    OrderItems = ids?.Count == 1 && orderItemsLookup.TryGetValue(ids[0], out var items) ? items : new List<BookingOrderItemViewModel>()
                };
            }).ToList();

            var statusEntities = await _context.tblBooking_status
                .Where(s => s.isActive)
                .OrderBy(s => s.StatusName)
                .Select(s => new { s.IdStatus, s.StatusName })
                .ToListAsync();

            var statuses = statusEntities
                .Select(s => new BookingStatusOption
                {
                    Id = s.IdStatus,
                    Name = s.StatusName ?? "Không xác định",
                    BadgeClass = BookingStatusHelper.GetBadgeClass(s.StatusName)
                })
                .ToList();

            var branches = await readableBranches
                .OrderBy(b => b.BranchName)
                .Select(b => new SelectOption
                {
                    Id = b.IdBranch,
                    Name = string.IsNullOrWhiteSpace(b.BranchName) ? $"Chi nhánh #{b.IdBranch}" : b.BranchName!
                })
                .ToListAsync();

            var customers = await _context.tblCustomer
                .Where(c => c.IsActive && readableBookings.Any(b => b.IdCustomer == c.IdCustomer))
                .OrderBy(c => c.FullName)
                .Select(c => new SelectOption
                {
                    Id = c.IdCustomer,
                    Name = string.IsNullOrWhiteSpace(c.FullName) ? $"Khách #{c.IdCustomer}" : c.FullName!
                })
                .ToListAsync();

            var menuItems = await _context.tblMenuItem
                .Where(m => m.IsActive)
                .OrderBy(m => m.Title)
                .Select(m => new SelectOption
                {
                    Id = m.IdMenuItem,
                    Name = m.Title ?? $"Món #{m.IdMenuItem}"
                })
                .ToListAsync();

            menuItems.AddRange((await new ComboCatalog(_context).Available(orderType:OrderType.DineIn).ToListAsync()).Select(c=>new SelectOption{Id=-c.IdCombo,Name="Combo: "+c.Name}));
            var counters = bookingCards
                .GroupBy(b => b.StatusId ?? -1)
                .ToDictionary(g => g.Key, g => g.Count());

            var viewModel = new BookingManagementViewModel
            {
                View = view, Search = search, Page = page, TotalPages = totalPages, TotalCount = totalCount, Kpis = kpis, HasDateFilter = date.HasValue,
                SelectedDate = targetDate,
                SelectedBranchId = branchId,
                SelectedStatusId = statusId,
                Bookings = bookingCards,
                Branches = branches,
                Statuses = statuses,
                Customers = customers,
                MenuItems = menuItems,
                StatusCounters = counters
            };

            return View(viewModel);
        }

        [HttpGet]
        public async Task<IActionResult> Counter()
        {
            var branches = ReadableBranches();
            var globalCustomers = await new AccessControl(_context, HttpContext.RequestServices.GetRequiredService<IConfiguration>()).RouteAsync(User, "Customer", "Index");
            return View(new CounterBookingViewModel { BookingDate = BookingSchedule.VietnamNow.Date.AddDays(1), TimeSlot = "18:00", NumberGuests = 2,
                Branches = await branches.AsNoTracking().ToListAsync(),
                Customers = await _context.tblCustomer.AsNoTracking().Where(c => c.IsActive && (globalCustomers ||
                    _context.tblBooking.Any(b => b.IdCustomer == c.IdCustomer && branches.Any(br => br.IdBranch == b.IdBranch)))).ToListAsync(),
                Menu = await new ComboCatalog(_context).ProductsAsync(),
                Tables = await _context.tblTables.AsNoTracking().Include(t => t.Area).Where(t => t.isActive && t.Area != null && branches.Any(b => b.IdBranch == t.Area.IdBranch)).ToListAsync() });
        }
        private async Task<List<tblOrder_detail>> CounterLinesAsync(BookingCreateRequest request)
        {
            if (request.Items.Count > 20) throw new OrderValueException("Tối đa 20 dòng món mỗi lần tạo Booking.");
            var selected = request.Items.Where(i => i.MenuItemId != 0).ToArray();
            if (selected.Any(i => i.Quantity is < 1 or > 100)) throw new OrderValueException("Quantity must be 1-100.");
            var lines=new List<tblOrder_detail>();
            foreach(var item in selected)
            {
                var product=await new ComboCatalog(_context).ProductAsync(item.MenuItemId,request.BranchId)
                    ??throw new OrderValueException("Product/Combo unavailable at branch.");
                lines.Add(ComboCatalog.Line(product,item.Quantity));
            }
            return lines;
        }
        private async Task<bool> CounterCustomerAllowedAsync(int customerId, int branchId)
        {
            var access = new AccessControl(_context, HttpContext.RequestServices.GetRequiredService<IConfiguration>());
            return await access.RouteAsync(User, "Customer", "Index") ||
                await _context.tblBooking.AnyAsync(b => b.IdCustomer == customerId && b.IdBranch == branchId);
        }
        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> CounterQuote(BookingCreateRequest request)
        {
            if (!ModelState.IsValid) return BadRequest(new { message = "Kiểm tra thông tin đặt bàn và số lượng." });
            var branch = await ReadableBranches().SingleOrDefaultAsync(b => b.IdBranch == request.BranchId);
            if (await GetBranchActorAsync(branch, BookingBranchOperation.CreateOrder) == null) return Forbid();
            if (!string.IsNullOrWhiteSpace(request.PromotionCode) &&
                !await new AccessControl(_context, HttpContext.RequestServices.GetRequiredService<IConfiguration>()).RouteAsync(User, "Bookings", "ApplyPromotion")) return Forbid();
            if (request.CustomerId is int selectedCustomer && !await CounterCustomerAllowedAsync(selectedCustomer, branch!.IdBranch)) return Forbid();
            try
            {
                var lines = await CounterLinesAsync(request); var goods = OrderMoney.Sum(lines.Select(l => l.Amount));
                var discount = 0;
                if (!string.IsNullOrWhiteSpace(request.PromotionCode))
                {
                    var quote = await new PromotionCatalogService(_context).QuoteAsync(branch!.IdBranch, goods, request.PromotionCode,OrderMoney.Sum(lines.Where(l=>l.IdCombo.HasValue).Select(l=>l.Amount)));
                    var customer = await _context.tblCustomer.SingleOrDefaultAsync(c => c.IdCustomer == request.CustomerId && c.IsActive);
                    var identity = new tblOrder { IdCustomer = customer?.IdCustomer, Booking = new tblBooking { IdCustomer = customer?.IdCustomer, IdBranch = branch!.IdBranch } };
                    await PromotionCustomerIdentity.RequireOrderAsync(_context, identity);
                    var id = await _context.tblPromotion.Where(p => p.Code == quote.Code).Select(p => p.IdPromotion).SingleAsync();
                    await new PromotionUsageService(_context, _settlement).CheckAvailableAsync(id, customer!.IdCustomer);
                    discount = quote.DiscountAmount;
                }
                return Json(new { goods, discount, payable = OrderMoney.Payable(goods, 0, discount), message = "Báo giá xem trước; server kiểm tra lại khi lưu." });
            }
            catch (Exception ex) when (ex is OrderValueException or PromotionSchemaUnavailableException) { return Conflict(new { message = ex.Message }); }
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(BookingCreateRequest request)
        {
            if (!ModelState.IsValid)
            {
                var error = ModelState.Values.SelectMany(v => v.Errors).FirstOrDefault()?.ErrorMessage ?? "Dữ liệu không hợp lệ";
                return Json(new { success = false, message = error });
            }

            var bookingDate = request.BookingDate.Date;
            var normalizedTimeSlot = (request.TimeSlot ?? string.Empty).Trim();
            try { normalizedTimeSlot = BookingSchedule.RequireFuture(bookingDate, normalizedTimeSlot); }
            catch (OrderValueException ex) { return BadRequest(new { success = false, message = ex.Message }); }
            await using var transaction = await PaymentTransaction.BeginAsync(_context);
            tblTable? table = null;
            if (request.TableId is int tableId)
            {
                await PaymentTransaction.LockTableAsync(_context, tableId);
                table = await _context.tblTables.Include(t => t.Area)
                    .FirstOrDefaultAsync(t => t.IdTable == tableId && t.isActive);
                if (table?.Area?.IdBranch == null || (request.BranchId.HasValue && request.BranchId != table.Area.IdBranch))
                    return Conflict(new { success = false, message = "Bàn phải đang hoạt động và thuộc chi nhánh của đặt bàn." });
            }
            var branchId = request.BranchId ?? table?.Area?.IdBranch;
            var branch = branchId is int id ? await _context.tblBranch.FindAsync(id) : null;
            if (await GetBranchActorAsync(branch, BookingBranchOperation.CreateOrder) == null)
                return StatusCode(403, new { success = false, message = "Bạn không có quyền tạo đặt bàn tại chi nhánh này." });
            if (!string.IsNullOrWhiteSpace(request.PromotionCode) &&
                !await new AccessControl(_context, HttpContext.RequestServices.GetRequiredService<IConfiguration>()).RouteAsync(User, "Bookings", "ApplyPromotion"))
                return StatusCode(403, new { success = false, message = "Tạo Booking có mã cần thêm quyền áp dụng khuyến mãi tại quầy." });
            if (table != null && !await TableAvailability.AvailableAsync(_context,table.IdTable,bookingDate,normalizedTimeSlot,null,false,branch!.IdBranch,request.NumberGuests))
                return Conflict(new { success = false, message = "Bàn đã được đặt trong khung giờ này." });

            tblCustomer? customer = null;

            if (request.CustomerId.HasValue)
            {
                if (!await CounterCustomerAllowedAsync(request.CustomerId.Value, branch!.IdBranch)) return Forbid();
                customer = await _context.tblCustomer.FirstOrDefaultAsync(c => c.IdCustomer == request.CustomerId.Value && c.IsActive);
                if (customer == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy khách hàng đã chọn." });
                }
            }

            if (customer == null && !string.IsNullOrWhiteSpace(request.CustomerName))
            {
                customer = new tblCustomer
                {
                    FullName = request.CustomerName,
                    PhoneNumber = request.CustomerPhone,
                    IsActive = true
                };
                _context.tblCustomer.Add(customer);
            }

            var booking = new tblBooking
            {
                Customer = customer!,
                Branch = branch!,
                IdBranch = branchId,
                BookingDate = bookingDate,
                TimeSlot = normalizedTimeSlot,
                NumberGuests = request.NumberGuests,
                Note = request.Note,
                isActive = true,
                IdStatus = await GetDefaultBookingStatusIdAsync()
            };

            if (table != null)
            {
                booking.IdTable = table.IdTable;

                var reservedStatusId = await GetReservedTableStatusIdAsync();
                if (reservedStatusId.HasValue)
                {
                    table.IdStatus = reservedStatusId.Value;
                }
            }

            _context.tblBooking.Add(booking);

            try
            {
                var lines = await CounterLinesAsync(request);
                tblOrder? initialOrder = null;
                if (lines.Count == 0 && !string.IsNullOrWhiteSpace(request.PromotionCode))
                    throw new OrderValueException("Chỉ áp dụng khuyến mãi khi đã có món và Order.");
                if (lines.Count > 0)
                {
                    if (!string.IsNullOrWhiteSpace(request.PromotionCode))
                    {
                        await PromotionSchema.RequireAsync(_context);
                        if (customer?.IdUser == null) throw new OrderValueException("Khuyến mãi cần chọn hồ sơ khách liên kết tài khoản thật; không tạo tài khoản giả cho khách vãng lai.");
                    }
                    initialOrder = BookingOrderCreation.StageForNewBooking(_context, booking, BookingSchedule.VietnamNow);
                    initialOrder.IsPristineDraft = false;
                    initialOrder.IdUser = await GetBranchActorAsync(branch, BookingBranchOperation.CreateOrder);
                    foreach (var line in lines) initialOrder.tblOrder_detail.Add(line);
                    initialOrder.TotalAmount = OrderMoney.Sum(lines.Select(l => l.Amount));
                    initialOrder.OriginalAmount = OrderMoney.Sum(lines.Select(l => OrderMoney.Line(l.Quantity!.Value, l.OriginalPrice!.Value)));
                }
                await _context.SaveChangesAsync();
                if (initialOrder != null && !string.IsNullOrWhiteSpace(request.PromotionCode))
                {
                    await OrderPromotionService.StageSnapshotAsync(_context, initialOrder, request.PromotionCode);
                    await new PromotionUsageService(_context, _settlement).CheckAvailableAsync(initialOrder.Promotion!.IdPromotion, initialOrder.IdCustomer!.Value, initialOrder.IdOrder);
                    await _context.SaveChangesAsync();
                }
                if (initialOrder != null) OrderMoney.AssertInvariant(initialOrder, initialOrder.tblOrder_detail, _settlement.RedeemUnitVnd);
                if(booking.IdTable is int createdTable){await TableAvailability.RefreshAsync(_context,createdTable);await _context.SaveChangesAsync();}
                await transaction.CommitAsync();
                if (initialOrder != null) return Json(new { success = true, redirectUrl = Url.Action(nameof(CurrentOrder), new { bookingId = booking.IdBooking, orderId = initialOrder.IdOrder }) });
            }
            catch (Exception ex) when (ex is OrderValueException or PromotionSchemaUnavailableException)
            { return Conflict(new { success = false, message = ex.Message }); }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tạo đặt bàn mới");
                return Json(new { success = false, message = "Không thể lưu đặt bàn. Vui lòng thử lại." });
            }

            return Json(new { success = true, redirectUrl = Url.Action(nameof(Index), new { date = bookingDate.ToString("yyyy-MM-dd") }) });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AssignTable(BookingAssignRequest request, [FromServices] IConfiguration configuration)
        {
            if (!ModelState.IsValid)
                return Json(new { success = false, message = "Thông tin gắn bàn không hợp lệ." });

            tblBooking booking;
            tblTable table;
            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
                var isSqlServer = _context.Database.IsSqlServer();
                // Match CheckIn: acquire the Booking lock before reading its current table.
                if (isSqlServer)
                    await _context.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT [IdBooking] FROM [tblBooking] WITH (UPDLOCK, HOLDLOCK) WHERE [IdBooking] = {request.BookingId}");

                var selectedBooking = await _context.tblBooking.Include(b => b.Customer).Include(b => b.Branch)
                    .SingleOrDefaultAsync(b => b.CheckoutCompleted && b.IdBooking == request.BookingId);
                if (selectedBooking == null || !selectedBooking.CheckoutCompleted)
                    return Json(new { success = false, message = "Không tìm thấy đặt bàn." });
                booking = selectedBooking;

                var servingStatusId = await GetServingBookingStatusIdAsync();
                var reservedBookingStatusId = await GetDefaultBookingStatusIdAsync();
                if (!booking.CheckoutCompleted || !booking.isActive || !booking.IdStatus.HasValue ||
                    (booking.IdStatus != reservedBookingStatusId && booking.IdStatus != servingStatusId))
                    return Json(new { success = false, message = "Đặt bàn không ở trạng thái cho phép gắn hoặc chuyển bàn." });

                if (booking.IdBranch is not int branchId || booking.Branch?.IsActive != true)
                    return Json(new { success = false, message = "Cần xác minh chi nhánh của đặt bàn trước khi gắn bàn." });

                if (await BookingBranchAccess.GetAuthorizedUserIdAsync(_context, configuration, User,
                    booking.Branch, BookingBranchOperation.AssignTable) is not int assignmentActor)
                    return StatusCode(403, new { success = false, message = "Bạn không có quyền gắn bàn tại chi nhánh này." });

                var tableIds = new[] { request.TableId, booking.IdTable ?? request.TableId }.Distinct().OrderBy(id => id).ToArray();
                if (isSqlServer)
                {
                    foreach (var tableId in tableIds)
                        await _context.Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT [IdTable] FROM [tblTables] WITH (UPDLOCK, HOLDLOCK) WHERE [IdTable] = {tableId}");
                }

                var tables = await _context.tblTables.Include(t => t.Area).Where(t => tableIds.Contains(t.IdTable)).ToListAsync();
                var selectedTable = tables.SingleOrDefault(t => t.IdTable == request.TableId && t.isActive);
                if (selectedTable == null)
                    return Json(new { success = false, message = "Bàn không tồn tại hoặc đã ngưng sử dụng." });
                table = selectedTable;

                var previousTable = tables.SingleOrDefault(t => t.IdTable == booking.IdTable && t.IdTable != table.IdTable);
                if (table.Area?.IdBranch != branchId || (tableIds.Length > 1 && previousTable?.Area?.IdBranch != branchId))
                    return Json(new { success = false, message = "Bàn phải thuộc đúng chi nhánh của đặt bàn. Cần đối soát nếu bàn hiện tại sai chi nhánh." });

                var bookingSlot = (booking.TimeSlot ?? string.Empty).Trim();
                if(TableAvailability.ReservationExpired(booking))
                    return Conflict(new{success=false,message="Đặt bàn đã hết khung giờ. Cần xử lý lại lịch hẹn hợp lệ trước khi xếp bàn."});
                if(!await IsTableAvailableAsync(table.IdTable,booking.BookingDate,bookingSlot,booking.IdBooking,
                    booking.IdStatus==servingStatusId||booking.ServiceStartedAtUtc.HasValue,branchId,booking.NumberGuests))
                    return Conflict(new{success=false,message="Bàn không đủ chỗ, đang phục vụ hoặc xung đột lịch."});
                var previouslyAssigned = booking.IdTable.HasValue;
                booking.IdTable = table.IdTable;
                await TableAvailability.RefreshAsync(_context,tableIds);
                await new BookingWorkflowJournal(_context).ConfirmAsync(booking, table, assignmentActor, previouslyAssigned);
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể gắn bàn cho đặt bàn {BookingId}", request.BookingId);
                return Json(new { success = false, message = "Không thể lưu thay đổi. Vui lòng thử lại." });
            }

            // Confirmation email is delivered exclusively through the committed Outbox.
            return Json(new
            {
                success = true,
                table = new
                {
                    id = table.IdTable,
                    name = table.TableName ?? $"Bàn #{table.IdTable}",
                    area = table.Area?.AreaName
                }
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CheckIn(int bookingId, int? orderId = null)
        {
            if (!ModelState.IsValid || bookingId <= 0 || orderId is <= 0) return BadRequest();
            await using var transaction = await PaymentTransaction.BeginAsync(_context);
            await PaymentTransaction.LockBookingAsync(_context, bookingId);
            var booking = await _context.tblBooking
                .Include(b => b.Branch)
                .Include(b => b.Table).ThenInclude(t => t!.Area)
                .FirstOrDefaultAsync(b => b.IdBooking == bookingId && b.isActive);

            if (booking == null)
            {
                return Json(new { success = false, message = "Không tìm thấy đặt bàn." });
            }

            if (!booking.IdTable.HasValue)
            {
                return Json(new { success = false, message = "Đặt bàn này chưa được xếp bàn." });
            }

            var lifecycle = BookingOrderGuards.GetBookingLifecycle(booking);
            if (!BookingOrderGuards.CanEditBooking(lifecycle) || booking.ServiceEndedAtUtc.HasValue)
                return Json(new { success = false, message = "Đặt bàn không ở trạng thái cho phép nhận bàn." });

            if (await BookingBranchAccess.GetAuthorizedUserIdAsync(_context,
                HttpContext.RequestServices.GetRequiredService<IConfiguration>(), User, booking.Branch,
                BookingBranchOperation.CheckIn) == null)
                return StatusCode(403, new { success = false, message = "Bạn không có quyền nhận bàn tại chi nhánh này." });

            await PaymentTransaction.LockTableAsync(_context, booking.IdTable.Value);
            var table = booking.Table;
            if (table != null) await _context.Entry(table).ReloadAsync();
            if (table == null || !table.isActive || table.Area?.IdBranch != booking.IdBranch)
                return Json(new { success = false, message = "Không tìm thấy bàn hoạt động thuộc chi nhánh của đặt bàn." });
            if(lifecycle==BookingLifecycle.Reserved&&!TableAvailability.CanCheckIn(booking))
                return Conflict(new{success=false,message=TableAvailability.ReservationExpired(booking)
                    ?"Đặt bàn đã hết khung giờ. Cần xử lý lại lịch hẹn và kiểm tra bàn trước khi nhận khách."
                    :"Chỉ nhận bàn sớm tối đa 15 phút so với giờ hẹn hợp lệ."});
            if (!await TableAvailability.AvailableAsync(_context,table.IdTable,booking.BookingDate,booking.TimeSlot,booking.IdBooking,true,booking.IdBranch,booking.NumberGuests))
                return Conflict(new { success = false, message = "Bàn có Booking đang phục vụ hoặc lịch hẹn xung đột. Cần đối soát trước khi check-in." });

            await PaymentTransaction.LockBookingOrdersAsync(_context, bookingId);
            var checkInOrders = await _context.tblOrder.Where(o => o.IdBooking == booking.IdBooking).Take(2).ToListAsync();
            if (checkInOrders.Count > 1 && orderId.HasValue && !await _context.tblOrder.AnyAsync(o => o.IdOrder == orderId && o.IdBooking == bookingId))
                return NotFound(new { success = false, message = "Order không thuộc Booking được nhận bàn." });
            if (checkInOrders.Count > 1 && lifecycle == BookingLifecycle.Serving)
                return Json(new { success = true, alreadyCheckedIn = true, redirectUrl = Url.Action(nameof(Details), new { id = bookingId }) });
            if (checkInOrders.Count > 1)
                return Conflict(new { success = false, message = "Booking có nhiều Order; không thể nhận bàn tự động." });
            var order = checkInOrders.SingleOrDefault();
            if (orderId.HasValue && order?.IdOrder != orderId)
                return NotFound(new { success = false, message = "Order không thuộc Booking được nhận bàn." });
            if (order?.TimeOut.HasValue == true)
                return Json(new { success = false, message = "Đơn đã kết thúc phục vụ, không thể nhận bàn lại." });
            var now = DateTime.Now;
            if (lifecycle == BookingLifecycle.Reserved)
            {
                // Record only a new service start. Preserve historical Order clocks as stored.
                booking.ServiceStartedAtUtc ??= DateTime.UtcNow;
                if (order != null && !order.PaymentTime.HasValue && !order.HasVoidMarker)
                {
                    order.IdTable = booking.IdTable;
                    order.TimeIn ??= now;
                    if (order.OrderDate == default) order.OrderDate = now;
                }
            }

            var servingTableStatusId = await GetServingTableStatusIdAsync();
            if (servingTableStatusId.HasValue)
            {
                table.IdStatus = servingTableStatusId.Value;
            }

            var servingBookingStatusId = await GetServingBookingStatusIdAsync();
            if (servingBookingStatusId.HasValue)
            {
                booking.IdStatus = servingBookingStatusId.Value;
            }

            try
            {
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể xác nhận khách nhận bàn cho đặt bàn {BookingId}", bookingId);
                return Json(new { success = false, message = "Không thể cập nhật trạng thái. Vui lòng thử lại." });
            }

            return Json(new
            {
                success = true,
                orderId = order?.IdOrder,
                currentOrderUrl = Url.Action(nameof(CurrentOrder), new { bookingId = booking.IdBooking, orderId = order?.IdOrder }),
                redirectUrl = Url.Action("Index", "Book", new { area = "Admin", highlightBookingId = booking.IdBooking })
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public Task<IActionResult> CompleteOrder(BookingPaymentRequest request) =>
            SettleOrderCoreAsync(request, allowBookingOnly: true);

        [HttpPost]
        [ValidateAntiForgeryToken]
        public Task<IActionResult> SettleOrder(BookingPaymentRequest request) =>
            SettleOrderCoreAsync(request, allowBookingOnly: false);

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VoidOrder(int bookingId, int orderId, string? reason)
        {
            reason = reason?.Trim();
            if (!ModelState.IsValid || bookingId <= 0 || orderId <= 0 || string.IsNullOrEmpty(reason) || reason.Length > 500)
                return BadRequest(new { success = false, message = "Nhập lý do huỷ đơn từ 1 đến 500 ký tự." });

            try
            {
                await using var transaction = await PaymentTransaction.BeginAsync(_context);
                await PaymentTransaction.LockBookingAsync(_context, bookingId);
                var booking = await _context.tblBooking.Include(b => b.Branch).SingleOrDefaultAsync(b => b.CheckoutCompleted && b.IdBooking == bookingId);
                if (booking == null) return NotFound();
                if (await GetVoidActorAsync(booking) is not int userId)
                    return StatusCode(403, new { success = false, message = "Bạn không có quyền huỷ đơn tại chi nhánh này." });

                await PaymentTransaction.LockOrderForBookingAsync(_context, bookingId, orderId);
                var order = await _context.tblOrder.Include(o => o.tblOrder_detail)
                    .SingleOrDefaultAsync(o => o.IdOrder == orderId && o.IdBooking == bookingId);
                if (order == null) return NotFound();
                if (!BookingOrderGuards.CanEditBooking(BookingOrderGuards.GetBookingLifecycle(booking)) ||
                    booking.ServiceEndedAtUtc.HasValue)
                    return Conflict(new { success = false, message = "Đặt bàn không ở trạng thái cho phép huỷ đơn." });

                if (booking.IdCustomer is int customerId)
                    await PaymentTransaction.LockCardAsync(_context, customerId);
                var evidence = (await BookingFinancialEvidence.ReadAsync(_context, _settlement, booking, [order]))[orderId];
                var redirectUrl = Url.Action(nameof(CurrentOrder), new { bookingId, orderId });
                if (BookingOrderGuards.GetOrderReadiness(evidence) == OrderReadiness.Voided)
                    return Json(new { success = true, alreadyVoided = true, redirectUrl });
                if (!OrderVoidPolicy.CanVoid(booking, order, evidence))
                {
                    if (order.PaymentTime.HasValue || evidence.Payments is { Count: > 0 })
                        return Conflict(new { success = false, message = "Đơn có dữ liệu thanh toán. Vui lòng đối soát trước khi huỷ." });
                    return Conflict(new
                    {
                        success = false,
                        message = order.tblOrder_detail.Count > 0
                            ? "Chưa xác minh được trạng thái chế biến. Vui lòng đối soát trước khi huỷ đơn có món."
                            : "Chỉ huỷ được đơn nháp xác minh chưa từng có món và chưa có giao dịch. Vui lòng đối soát."
                    });
                }

                order.VoidedAtUtc = DateTime.UtcNow;
                await new PromotionUsageService(_context, _settlement).ReleaseAsync(order.IdOrder);
                order.VoidedByUserId = userId;
                order.VoidReason = reason;
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                return Json(new { success = true, alreadyVoided = false, redirectUrl });
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException or DbUpdateException)
            {
                _logger.LogWarning(ex, "Không thể huỷ đơn {OrderId} của đặt bàn {BookingId}", orderId, bookingId);
                return StatusCode(503, new { success = false, message = "Chưa thể xác nhận kết quả huỷ đơn. Vui lòng tải lại." });
            }
        }

        private Task<int?> GetVoidActorAsync(tblBooking booking) =>
            GetBranchActorAsync(booking.Branch, BookingBranchOperation.VoidOrder);

        private Task<int?> GetBranchActorAsync(tblBranch? branch, BookingBranchOperation operation) =>
            BookingBranchAccess.GetAuthorizedUserIdAsync(_context,
                HttpContext.RequestServices.GetRequiredService<IConfiguration>(), User, branch,
                operation);

        private async Task<IActionResult> SettleOrderCoreAsync(BookingPaymentRequest request, bool allowBookingOnly)
        {
            if (!ModelState.IsValid || request.BookingId <= 0 || request.OrderId is <= 0 ||
                (!allowBookingOnly && !request.OrderId.HasValue) ||
                request.AmountGiven < 0 || request.PaymentMethod != BookingFinancialEvidence.Cash)
                return BadRequest(new { success = false, message = "Thông tin thanh toán tiền mặt không hợp lệ." });
            try
            {
                await using var transaction = await PaymentTransaction.BeginAsync(_context);
                await PaymentTransaction.LockBookingAsync(_context, request.BookingId);

                var booking = await _context.tblBooking.Include(b => b.Branch).Include(b => b.Customer)
                    .SingleOrDefaultAsync(b => b.CheckoutCompleted && b.IdBooking == request.BookingId);
                if (booking == null) return NotFound();
                if (await BookingBranchAccess.GetAuthorizedUserIdAsync(_context,
                    HttpContext.RequestServices.GetRequiredService<IConfiguration>(), User, booking.Branch,
                    BookingBranchOperation.SettleOrder) == null)
                    return StatusCode(403, new { success = false, message = "Bạn không có quyền thu tiền tại chi nhánh này." });

                // The legacy Booking-only route can resolve exactly one Order.
                if (allowBookingOnly)
                    await PaymentTransaction.LockBookingOrdersAsync(_context, request.BookingId);
                else
                    await PaymentTransaction.LockOrderForBookingAsync(_context, request.BookingId, request.OrderId!.Value);
                var orderId = await BookingOrderIdentity.ResolveAsync(_context, request.BookingId, request.OrderId);
                if (!orderId.HasValue)
                    return Conflict(new { success = false, message = "Chưa có hoá đơn để thanh toán." });
                if (allowBookingOnly && await _context.tblOrder.CountAsync(o => o.IdBooking == request.BookingId) != 1)
                    return Conflict(new { success = false, message = "Đường thanh toán cũ chỉ hỗ trợ đặt bàn có đúng một đơn." });
                var order = await _context.tblOrder.Include(o => o.tblOrder_detail)
                    .SingleAsync(o => o.IdOrder == orderId.Value && o.IdBooking == booking.IdBooking);
                // Old POST callers must not create a legacy receipt merely because an Order has no ledger rows yet.
                // Keep the endpoints for modules running with Ledger disabled, and retain branch/Order identity checks above.
                if(HttpContext.RequestServices.GetService<Microsoft.Extensions.Options.IOptions<KD_Restaurant.Options.PaymentLedgerOptions>>()?.Value.Enabled==true)
                    return Conflict(new{success=false,message="Vui lòng sử dụng Payment Ledger để chọn phương thức và ghi nhận từng khoản thu.",
                        redirectUrl=Url.Action("Index","PaymentLedger",new{area="Admin",orderId=order.IdOrder})});
                await PaymentLedgerStore.RequireLegacyAsync(_context,order.IdOrder);

                var lifecycle = BookingOrderGuards.GetBookingLifecycle(booking);
                // Financial evidence reads point history and its card before settlement can award points.
                if (booking.Customer is { } customer)
                    await PaymentTransaction.LockCardAsync(_context, customer.IdCustomer);
                var evidence = (await BookingFinancialEvidence.ReadAsync(_context, _settlement, booking, [order]))[order.IdOrder];
                var readiness = BookingOrderGuards.GetOrderReadiness(evidence);
                if (readiness == OrderReadiness.Paid &&
                    lifecycle is BookingLifecycle.Reserved or BookingLifecycle.Serving or BookingLifecycle.Finished)
                    return SettlementResult(booking, order.IdOrder, request.PrintReceipt, alreadyPaid: true);

                if (booking.ServiceEndedAtUtc.HasValue || booking.PrePayment.GetValueOrDefault() != 0 ||
                    !BookingOrderGuards.CanStartPayment(lifecycle, evidence))
                    return Conflict(new { success = false, message = "Đơn hoặc thanh toán chưa đủ điều kiện. Vui lòng đối soát trước khi thu tiền." });

                try { PromotionMoney.ConfirmForPayment(order, DateTime.UtcNow); }
                catch (OrderValueException ex) { return Conflict(new { success = false, message = ex.Message }); }
                var total = order.AmountAfterPromotion;
                if (request.AmountGiven < total)
                    return Conflict(new { success = false, message = "Số tiền khách trả chưa đủ để thanh toán." });

                order.TotalCost = total;
                await new PromotionUsageService(_context, _settlement).ReserveAsync(order);
                order.PointsRedeemed = 0;
                order.RedeemAmount = 0;
                await _settlement.MarkOrderPaidAsync(order, BookingFinancialEvidence.Cash);
                var cashLine = string.Format("Khách trả {0:N0} ₫ · Thối lại {1:N0} ₫", request.AmountGiven, request.AmountGiven - total);
                order.Notes = string.IsNullOrWhiteSpace(request.Notes) ? cashLine : $"{request.Notes}\n{cashLine}";
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                return SettlementResult(booking, order.IdOrder, request.PrintReceipt, alreadyPaid: false);
            }
            catch (BookingOrderIdentityException ex) { return IdentityError(ex); }
            catch (Exception ex) when (ex is OrderValueException or PromotionSchemaUnavailableException) { return Conflict(new { success = false, message = ex.Message }); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException or DbUpdateException)
            {
                _logger.LogWarning(ex, "Không thể thanh toán đơn cho đặt bàn {BookingId}", request.BookingId);
                return StatusCode(503, new { success = false, message = "Chưa thể xác nhận kết quả thanh toán. Vui lòng tải lại trước khi thu thêm tiền." });
            }
        }

        private IActionResult SettlementResult(tblBooking booking, int orderId, bool printReceipt, bool alreadyPaid) =>
            Json(new { success = true, alreadyPaid,
                redirectUrl = Url.Action(nameof(CurrentOrder), new { bookingId = booking.IdBooking, orderId }),
                receiptUrl = printReceipt ? Url.Action(nameof(Invoice), new { bookingId = booking.IdBooking, orderId, autoPrint = true }) : null });

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> FinishBooking(int bookingId)
        {
            if (!ModelState.IsValid || bookingId <= 0) return BadRequest();
            try
            {
                await using var transaction = await PaymentTransaction.BeginAsync(_context);
                await PaymentTransaction.LockBookingAsync(_context, bookingId);
                var booking = await _context.tblBooking.Include(b => b.Branch).SingleOrDefaultAsync(b => b.CheckoutCompleted && b.IdBooking == bookingId);
                if (booking == null) return NotFound();
                if (await BookingBranchAccess.GetAuthorizedUserIdAsync(_context,
                    HttpContext.RequestServices.GetRequiredService<IConfiguration>(), User, booking.Branch,
                    BookingBranchOperation.FinishBooking) is not int userId)
                    return StatusCode(403, new { success = false, message = "Bạn không có quyền kết thúc phục vụ tại chi nhánh này." });

                var lifecycle = BookingOrderGuards.GetBookingLifecycle(booking);
                if (lifecycle != BookingLifecycle.Serving || booking.ServiceEndedAtUtc.HasValue || booking.FinishedByUserId.HasValue)
                    return Conflict(new { success = false, message = "Chỉ đặt bàn đang phục vụ mới có thể kết thúc." });

                await PaymentTransaction.LockBookingOrdersAsync(_context, bookingId);
                var orders = await _context.tblOrder.AsNoTracking().Where(o => o.IdBooking == bookingId)
                    .Include(o => o.tblOrder_detail).ToListAsync();
                var evidence = await BookingFinancialEvidence.ReadAsync(_context, _settlement, booking, orders);
                if (!BookingOrderGuards.CanFinishBooking(new BookingServiceState(lifecycle, null, null),
                    evidence.Values, booking.PrePayment.GetValueOrDefault() == 0))
                    return Conflict(new { success = false, message = "Còn đơn hoặc giao dịch chưa xử lý. Vui lòng đối soát trước khi kết thúc phục vụ." });

                if (booking.IdTable is not int tableId)
                    return Conflict(new { success = false, message = "Đặt bàn chưa có bàn phục vụ hợp lệ. Vui lòng đối soát." });
                if (_context.Database.IsSqlServer())
                    await _context.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT [IdTable] FROM [tblTables] WITH (UPDLOCK, HOLDLOCK) WHERE [IdTable] = {tableId}");
                var table = await _context.tblTables.Include(t => t.Area).SingleOrDefaultAsync(t => t.IdTable == tableId);
                if (table == null || !table.isActive || table.Area?.IdBranch != booking.IdBranch)
                    return Conflict(new { success = false, message = "Bàn và chi nhánh không nhất quán. Vui lòng đối soát." });

                if(await _context.tblBooking.AnyAsync(b=>b.IdTable==tableId&&b.IdBooking!=bookingId&&b.isActive&&b.IdStatus==2))
                    return Conflict(new{success=false,message="Bàn đang gắn với nhiều lượt phục vụ; cần kiểm tra."});
                booking.ServiceEndedAtUtc = DateTime.UtcNow;
                booking.FinishedByUserId = userId;
                booking.isActive = false;
                booking.IdStatus = 4;
                await TableAvailability.RefreshAsync(_context,tableId);
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                return Json(new { success = true, redirectUrl = Url.Action(nameof(Index),
                    new { date = booking.BookingDate.ToString("yyyy-MM-dd") }) });
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException or DbUpdateException)
            {
                _logger.LogWarning(ex, "Không thể kết thúc phục vụ đặt bàn {BookingId}", bookingId);
                return StatusCode(503, new { success = false, message = "Chưa thể xác nhận kết quả kết thúc phục vụ. Vui lòng tải lại." });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateAdditionalOrder(BookingMenuRequest request)
        {
            if (!ModelState.IsValid || request.BookingId <= 0 || request.MenuItemId == 0 || request.Quantity <= 0)
                return BadRequest(new { success = false, message = "Thông tin đơn bổ sung không hợp lệ." });

            try
            {
                await using var transaction = await PaymentTransaction.BeginAsync(_context);
                await PaymentTransaction.LockBookingAsync(_context, request.BookingId);
                var booking = await _context.tblBooking.Include(b => b.Branch)
                    .SingleOrDefaultAsync(b => b.CheckoutCompleted && b.IdBooking == request.BookingId);
                if (booking == null) return NotFound();
                if (await BookingBranchAccess.GetAuthorizedUserIdAsync(_context,
                    HttpContext.RequestServices.GetRequiredService<IConfiguration>(), User, booking.Branch,
                    BookingBranchOperation.CreateOrder) is not int userId)
                    return StatusCode(403, new { success = false, message = "Bạn không có quyền mở đơn tại chi nhánh này." });

                var menuItem = await new ComboCatalog(_context).ProductAsync(request.MenuItemId,booking.IdBranch);
                if (menuItem == null)
                    return BadRequest(new { success = false, message = "Món không tồn tại hoặc đã ngưng phục vụ." });

                var order = await BookingOrderCreation.StageAdditionalAsync(_context, _settlement, booking, menuItem, request.Quantity, DateTime.Now);
                order.IdUser = userId;
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
                return Json(new { success = true, orderId = order.IdOrder,
                    redirectUrl = Url.Action(nameof(CurrentOrder), new { bookingId = booking.IdBooking, orderId = order.IdOrder }) });
            }
            catch (OrderItemEditException ex) { return Conflict(new { success = false, message = ex.Message }); }
            catch (OrderValueException ex) { return BadRequest(new { success = false, message = ex.Message }); }
            catch (Exception ex) when (ex is DbUpdateException or System.Data.Common.DbException or InvalidOperationException)
            {
                _logger.LogWarning(ex, "Không thể mở đơn bổ sung cho đặt bàn {BookingId}", request.BookingId);
                return StatusCode(503, new { success = false, message = "Chưa thể xác nhận kết quả mở đơn. Vui lòng tải lại trang." });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ApplyPromotion(int bookingId, int orderId, string? code, bool remove,
            [FromServices] OrderPromotionService promotions, bool redirect = false)
        {
            if (!ModelState.IsValid || bookingId <= 0 || orderId <= 0) return BadRequest();
            var booking = await _context.tblBooking.AsNoTracking().SingleOrDefaultAsync(b => b.CheckoutCompleted && b.IdBooking == bookingId);
            if (booking == null || !await _context.tblOrder.AnyAsync(o => o.IdOrder == orderId && o.IdBooking == bookingId))
                return NotFound();
            if (!await CanWriteBookingOrdersAsync(booking, "ApplyPromotion")) return Forbid();
            try
            {
                if (remove) await promotions.RemoveAsync(orderId);
                else await promotions.ApplyAsync(orderId, code ?? string.Empty);
                if (redirect) { TempData["PromotionNotice"] = remove ? "Đã gỡ khuyến mãi." : "Đã tính lại và áp dụng khuyến mãi."; return RedirectToAction(nameof(CurrentOrder), new { bookingId, orderId }); }
                return Json(new { success = true, redirectUrl = Url.Action(nameof(CurrentOrder), new { bookingId, orderId }) });
            }
            catch (Exception ex) when (ex is OrderValueException or PromotionSchemaUnavailableException) { if (redirect) { TempData["PromotionError"] = ex.Message; return RedirectToAction(nameof(CurrentOrder), new { bookingId, orderId }); } return Conflict(new { success = false, message = ex.Message }); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Data.Common.DbException or DbUpdateException)
            {
                _logger.LogWarning(ex, "Không thể cập nhật khuyến mãi đơn {OrderId}", orderId);
                if (redirect) { TempData["PromotionError"] = "Chưa thể cập nhật khuyến mãi. Vui lòng tải lại."; return RedirectToAction(nameof(CurrentOrder), new { bookingId, orderId }); }
                return StatusCode(503, new { success = false, message = "Chưa thể cập nhật khuyến mãi. Vui lòng tải lại." });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddMenuItem(BookingMenuRequest request)
        {
            if (!ModelState.IsValid || request.Quantity <= 0)
            {
                return Json(new { success = false, message = "Thông tin món không hợp lệ." });
            }

            try
            {
                var selectedOrderId = await BookingOrderIdentity.ResolveAsync(_context, request.BookingId, request.OrderId);
                await using var moneyTransaction = await OrderItemEditGuard.OpenAsync(_context, _settlement, request.BookingId, selectedOrderId);
                var booking = moneyTransaction.Booking;

                var menuItem = await new ComboCatalog(_context).ProductAsync(request.MenuItemId,booking.IdBranch);
                if (menuItem == null)
                {
                    return Json(new { success = false, message = "Món không tồn tại hoặc đã ngưng phục vụ." });
                }

                int unitPrice, originalPrice, lineAmount, orderTotal, originalTotal;
                try
                {
                    unitPrice = OrderMoney.CatalogPrice(menuItem.Price, menuItem.PriceSale);
                    originalPrice = OrderMoney.NonNegative(menuItem.Price);
                    lineAmount = OrderMoney.Line(request.Quantity, unitPrice);
                    var orderId = moneyTransaction.Order?.IdOrder ?? 0;
                    var existing = await _context.tblOrder_detail.AsNoTracking().Where(d => d.IdOrder == orderId).ToListAsync();
                    (orderTotal, originalTotal) = OrderMoney.Totals(existing.Append(new tblOrder_detail
                    { Quantity = request.Quantity, PriceSale = unitPrice, OriginalPrice = originalPrice, Amount = lineAmount }));
                    if (moneyTransaction.Order?.Promotion == null)
                        OrderMoney.AssertRedemption(moneyTransaction.Order ?? new tblOrder(), orderTotal, _settlement.RedeemUnitVnd);
                }
                catch (OrderValueException ex) { return BadRequest(new { success = false, message = ex.Message }); }

                if (!await CanWriteBookingOrdersAsync(booking))
                    return StatusCode(403, new { success = false, message = "Bạn không có quyền tạo hoặc chỉnh đơn tại chi nhánh này." });

                var order = moneyTransaction.Order;
                if (order == null)
                {
                    order = await BookingOrderCreation.StageFirstAsync(_context, booking, DateTime.Now);
                    await _context.SaveChangesAsync();
                }

                var detail = ComboCatalog.Line(menuItem,request.Quantity);
                detail.IdOrder=order.IdOrder;

                _context.tblOrder_detail.Add(detail);
                var repricedOrder = await SetOrderTotalsAsync(order.IdOrder, orderTotal, originalTotal);

                try
                {
                    await _context.SaveChangesAsync();
                    await moneyTransaction.CommitAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Không thể thêm món cho đặt bàn {BookingId}", request.BookingId);
                    return Json(new { success = false, message = "Không thể lưu món. Vui lòng thử lại." });
                }

                return Json(new
                {
                    success = true,
                    orderId = order.IdOrder,
                    item = new
                    {
                        id = detail.Id,
                        name = detail.DisplayName + (detail.IdCombo.HasValue ? " ("+detail.ComponentSummary+")":""),
                        quantity = detail.Quantity ?? 0,
                        unitPrice = unitPrice,
                        lineTotal = detail.Amount
                    },
                    totals = new
                    {
                        orderTotal, originalAmount = originalTotal, payableAmount = repricedOrder.PayableAmount,
                        promotionDiscountAmount = repricedOrder.PromotionDiscountAmount,
                        promotionCode = repricedOrder.Promotion?.PromotionCodeSnapshot,
                        redeemAmount = repricedOrder.RedeemAmount.GetValueOrDefault()
                    }
                });
            }
            catch (BookingOrderIdentityException ex) { return IdentityError(ex); }
            catch (OrderItemEditException ex) { return Conflict(new { success = false, message = ex.Message }); }
            catch (Exception ex) when (ex is System.Data.Common.DbException or DbUpdateException or InvalidOperationException)
            {
                _logger.LogWarning("Không thể khóa đơn để thêm món ({Type}).", ex.GetType().Name);
                return StatusCode(503, new { success = false, message = "Chưa thể chỉnh món. Vui lòng tải lại trang để kiểm tra trạng thái đơn." });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateOrderItem(BookingOrderUpdateRequest request)
        {
            if (!ModelState.IsValid || request.Quantity <= 0)
            {
                return Json(new { success = false, message = "Số lượng món không hợp lệ." });
            }

            try
            {
                var target = await _context.tblOrder_detail.AsNoTracking().Where(d => d.Id == request.DetailId)
                    .Select(d => new { d.IdOrder, d.Order.IdBooking }).FirstOrDefaultAsync();
                if (target?.IdBooking == null) return Conflict(new { success = false, message = "Không xác định được đơn/đặt bàn của món." });
                if ((request.OrderId.HasValue && request.OrderId != target.IdOrder) ||
                    (request.BookingId.HasValue && request.BookingId != target.IdBooking))
                    return NotFound(new { success = false, message = "Món không thuộc Order/Booking được chỉ định." });
                // Detail-only legacy callers still pass through the unchanged cardinality/locked guard.
                await using var moneyTransaction = await OrderItemEditGuard.OpenAsync(_context, _settlement,
                    request.BookingId ?? target.IdBooking.Value, request.OrderId ?? target.IdOrder);
                if (moneyTransaction.RequiresExplicitOrderId && !request.OrderId.HasValue) return Conflict();
                if (!await CanWriteBookingOrdersAsync(moneyTransaction.Booking)) return StatusCode(403);
                var detail = await _context.tblOrder_detail
                    .Include(d => d.MenuItem)
                    .Include(d => d.Order)
                    .FirstOrDefaultAsync(d => d.Id == request.DetailId);

                if (detail == null)
                {
                    return Json(new { success = false, message = "Không tìm thấy món cần cập nhật." });
                }
                if (detail.IdOrder != moneyTransaction.Order?.IdOrder)
                    return Conflict(new { success = false, message = "Liên kết món đã thay đổi. Vui lòng tải lại trang." });

                if(!request.Remove&&request.Quantity>detail.Quantity.GetValueOrDefault()&&detail.IdCombo is int comboId)
                {
                    await new ComboCatalog(_context).RequireCartScopeAsync([new CartItem{IdCombo=comboId}],OrderType.DineIn);
                    // Existing lines retain their purchased recipe and price. Check those components, not a later catalog recipe.
                    var componentIds=detail.ComboComponents.Select(c=>c.IdMenuItem).ToArray();
                    if(componentIds.Length==0||await _context.tblMenuItem.CountAsync(m=>componentIds.Contains(m.IdMenuItem)&&m.IsActive&&m.Category!=null&&m.Category.IsActive)!=componentIds.Length||
                        !await _context.Combos.AnyAsync(c=>c.IdCombo==comboId&&c.IsActive&&(c.ApplyToAllBranches||c.Branches.Any(b=>b.IdBranch==moneyTransaction.Booking.IdBranch))))
                        return Conflict(new { success=false,message="Combo hoặc món thành phần không còn khả dụng tại chi nhánh." });
                }

                int lineAmount = 0, orderTotal, originalTotal;
                try
                {
                    if (!request.Remove) lineAmount = OrderMoney.Line(request.Quantity, OrderMoney.SnapshotPrice(detail.PriceSale, detail.MenuItem));
                    var others = await _context.tblOrder_detail.AsNoTracking()
                        .Where(d => d.IdOrder == detail.IdOrder && d.Id != detail.Id).ToListAsync();
                    if (!request.Remove) others.Add(new tblOrder_detail { Quantity = request.Quantity, PriceSale = detail.PriceSale,
                        OriginalPrice = detail.OriginalPrice, Amount = lineAmount });
                    (orderTotal, originalTotal) = OrderMoney.Totals(others);
                    if (moneyTransaction.Order!.Promotion == null)
                        OrderMoney.AssertRedemption(moneyTransaction.Order, orderTotal, _settlement.RedeemUnitVnd);
                }
                catch (OrderValueException ex) { return BadRequest(new { success = false, message = ex.Message }); }

                if (request.Remove)
                {
                    _context.OrderComboComponents.RemoveRange(detail.ComboComponents);
                    _context.tblOrder_detail.Remove(detail);
                }
                else
                {
                    detail.Quantity = request.Quantity;
                    detail.Amount = lineAmount;
                }
                var repricedOrder = await SetOrderTotalsAsync(detail.IdOrder, orderTotal, originalTotal);

                try
                {
                    await _context.SaveChangesAsync();
                    await moneyTransaction.CommitAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Không thể cập nhật món {DetailId}", request.DetailId);
                    return Json(new { success = false, message = "Không thể cập nhật món. Vui lòng thử lại." });
                }

                return Json(new
                {
                    success = true,
                    orderId = detail.IdOrder,
                    removed = request.Remove,
                    item = request.Remove ? null : new
                    {
                        id = detail.Id,
                        name = detail.DisplayName + (detail.IdCombo.HasValue ? " ("+detail.ComponentSummary+")":""),
                        quantity = detail.Quantity ?? 0,
                        lineTotal = detail.Amount
                    },
                    totals = new
                    {
                        orderTotal, originalAmount = originalTotal, payableAmount = repricedOrder.PayableAmount,
                        promotionDiscountAmount = repricedOrder.PromotionDiscountAmount,
                        promotionCode = repricedOrder.Promotion?.PromotionCodeSnapshot,
                        redeemAmount = repricedOrder.RedeemAmount.GetValueOrDefault()
                    }
                });
            }
            catch (OrderItemEditException ex) { return Conflict(new { success = false, message = ex.Message }); }
            catch (Exception ex) when (ex is System.Data.Common.DbException or DbUpdateException or InvalidOperationException)
            {
                _logger.LogWarning("Không thể khóa đơn để cập nhật món ({Type}).", ex.GetType().Name);
                return StatusCode(503, new { success = false, message = "Chưa thể chỉnh món. Vui lòng tải lại trang để kiểm tra trạng thái đơn." });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(BookingCancelRequest request, [FromServices] IConfiguration configuration)
        {
            const int cancelledStatusId = 3;
            if (!ModelState.IsValid || request.BookingId <= 0 || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 200 ||
                (request.StatusId.HasValue && request.StatusId != cancelledStatusId))
                return BadRequest(new { success = false, message = "Thông tin huỷ không hợp lệ." });

            tblBooking booking;
            if (request.ReasonKind!=null)
            {
                if (request.NoShow || request.RestaurantCancel || request.ReasonKind is not ("absence" or "restaurant" or "customer")) return BadRequest();
                request.NoShow=request.ReasonKind=="absence";
                request.RestaurantCancel=request.ReasonKind=="restaurant";
            }
            if (request.NoShow && request.RestaurantCancel) return BadRequest();
            var reason = (request.NoShow ? BookingCancellationPolicy.NoShowPrefix :
                request.RestaurantCancel ? BookingCancellationPolicy.RestaurantPrefix : BookingCancellationPolicy.CustomerPrefix) + request.Reason!.Trim();
            try
            {
                await using var transaction = await PaymentTransaction.BeginAsync(_context);
                if (_context.Database.IsSqlServer())
                    await _context.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT [IdBooking] FROM [tblBooking] WITH (UPDLOCK, HOLDLOCK) WHERE [IdBooking] = {request.BookingId}");

                var selectedBooking = await _context.tblBooking.Include(b => b.Branch).Include(b => b.Customer)
                    .SingleOrDefaultAsync(b => b.CheckoutCompleted && b.IdBooking == request.BookingId);
                if (selectedBooking == null || !selectedBooking.CheckoutCompleted)
                    return NotFound(new { success = false, message = "Không tìm thấy đặt bàn." });
                booking = selectedBooking;

                if (booking.IdBranch is not int branchId || booking.Branch?.IsActive != true)
                    return Conflict(new { success = false, message = "Cần đối soát chi nhánh của đặt bàn." });

                if (await BookingBranchAccess.GetAuthorizedUserIdAsync(_context, configuration, User,
                    booking.Branch, BookingBranchOperation.Cancel) is not int userId)
                    return StatusCode(403, new { success = false, message = "Bạn không có quyền huỷ đặt bàn tại chi nhánh này." });

                if (booking.IdStatus == await GetServingBookingStatusIdAsync())
                    return Conflict(new { success = false, message = "Đặt bàn đang phục vụ. Hãy xử lý các nghĩa vụ và dùng quy trình kết thúc phục vụ." });
                if (!BookingCancellationPolicy.CanRequest(booking, request.NoShow, BookingSchedule.VietnamNow, configuration))
                    return Conflict(new { success = false, message = "Chỉ hủy theo yêu cầu khi chưa check-in/phục vụ và đủ điều kiện tài chính. Khách không đến chỉ ghi nhận sau giờ hẹn." });

                await PaymentTransaction.LockBookingOrdersAsync(_context, booking.IdBooking);
                var orders = await _context.tblOrder.Where(o => o.IdBooking == booking.IdBooking)
                    .Include(o => o.tblOrder_detail).ToListAsync();
                if (await _context.BookingCancellations.AnyAsync(c=>c.BookingId==booking.IdBooking))
                    return Conflict(new { success=false, message="Booking đã được xử lý." });
                var withRefund = !string.IsNullOrWhiteSpace(request.RefundPreview);
                BookingRefundObligation? obligation = null;
                if (withRefund && !request.NoShow && !request.RestaurantCancel) return BadRequest();
                if (!withRefund && !await BookingCancellationPolicy.FinanciallyAllowedAsync(_context, orders))
                    return Conflict(new { success=false, message="Có khoản thu hoặc giao dịch chưa được xác minh đóng; cần xử lý nghĩa vụ Payment Ledger trước khi hủy." });
                // Reuse the narrowly scoped audit-only writer grant after verified
                // terminal-unpaid evidence. Receipts/provider states stay immutable.
                var orderIds = orders.Select(o => o.IdOrder).ToArray();
                if (!withRefund && await PaymentLedgerStore.AvailableAsync(_context))
                    foreach (var id in await _context.OrderPayments.Where(p => orderIds.Contains(p.IdOrder)).Select(p => p.IdOrder).Distinct().ToListAsync())
                        _context.LedgerCustomerCancellationOrderIds.Add(id);

                if (withRefund && orders.Count == 0)
                    return Conflict(new { success=false, message="Đơn đã thay đổi. Vui lòng kiểm tra lại." });
                if (orders.Count > 0)
                {
                    if (!await _settlement.PaymentStoreAvailableAsync())
                        return Conflict(new { success = false, message = "Chưa xác minh được dữ liệu thanh toán. Cần đối soát trước khi huỷ." });

                    var outstanding = await _context.tblMomoPayment.AnyAsync(p => p.Order.IdBooking == booking.IdBooking &&
                        ((p.State != MomoPaymentState.Failed && (p.State != MomoPaymentState.Succeeded || p.Order.PaymentTime == null)) ||
                         (p.State == MomoPaymentState.Failed && p.TransId != null)));
                    if (outstanding)
                        return Conflict(new { success = false, message = "Còn giao dịch thanh toán cần đối soát. Không thu thêm tiền hoặc huỷ đặt bàn." });

                    if (booking.IdCustomer is int customerId)
                        await PaymentTransaction.LockCardAsync(_context, customerId);
                    var evidence = await BookingFinancialEvidence.ReadAsync(_context, _settlement, booking, orders);
                    if (evidence.Values.Any(o => BookingOrderGuards.GetOrderReadiness(o) is not (OrderReadiness.Open or OrderReadiness.Paid or OrderReadiness.Voided)
                        && !(withRefund && BookingOrderGuards.GetOrderReadiness(o)==OrderReadiness.Pending)) ||
                        !withRefund && orders.Any(o=>o.PaymentTime.HasValue && o.PaymentMethod is BookingFinancialEvidence.Cash or "Điểm thành viên"))
                        return Conflict(new { success = false, message = "Cần đối soát bằng chứng huỷ và thanh toán của đơn trước khi huỷ đặt bàn." });
                    if (orders.Any(o => !o.HasVoidMarker && !o.PaymentTime.HasValue) &&
                        await GetBranchActorAsync(booking.Branch, BookingBranchOperation.VoidOrder) == null)
                        return StatusCode(403, new { success = false, message = "Hủy đặt bàn có đơn mở cần thêm quyền Void Order." });
                    if (withRefund)
                    {
                        var preview = await RefundPreviewAsync(booking, orders);
                        obligation = request.NoShow ? preview?.Absence : preview?.Restaurant;
                        if (preview == null || obligation == null || preview.Token != request.RefundPreview)
                            return Conflict(new { success=false, message="Chứng từ hoặc quyền đã thay đổi. Hãy kiểm tra lại trước khi hủy." });
                        if (obligation.UsedPoints > 0 || obligation.ReversedEarn > 0)
                        {
                            if (booking.IdCustomer is not int owner) return Conflict(new { success=false, message="Không xác định được chủ thẻ." });
                            await new MembershipService(_context).ReverseBookingPointsAsync(owner,orders.Where(o=>o.PaymentTime.HasValue),request.NoShow);
                        }
                        _context.Add(obligation);
                        foreach(var open in orders.Where(o=>!o.PaymentTime.HasValue && !obligation.Sources.Any(s=>s.OrderId==o.IdOrder)))
                        {
                            if(!await BookingLedgerCancellation.AllowedAsync(_context,[open]))
                                return Conflict(new { success=false, message="Đơn mở cần đối soát." });
                            _context.LedgerCustomerCancellationOrderIds.Add(open.IdOrder);
                        }
                    }
                    var cancelledAt = DateTime.UtcNow;
                    foreach (var order in orders.Where(o => !o.HasVoidMarker && !o.PaymentTime.HasValue && obligation?.Sources.Any(s=>s.OrderId==o.IdOrder)!=true))
                    {
                        if (order.TimeIn.HasValue || order.TimeOut.HasValue)
                            return Conflict(new { success = false, message = "Đơn có dấu vết phục vụ; không tự hủy nghĩa vụ." });
                        await new PromotionUsageService(_context, _settlement).ReleaseAsync(order.IdOrder);
                        order.VoidedAtUtc = cancelledAt; order.VoidedByUserId = userId; order.VoidReason = reason;
                        _context.tblOrder_cancelled.Add(new tblOrder_cancelled { IdOrder = order.IdOrder, CancelledBy = userId,
                            CancelledTime = BookingSchedule.VietnamTime(cancelledAt), Description = reason });
                    }
                }

                if (booking.PrePayment.GetValueOrDefault() != 0)
                    return Conflict(new { success = false, message = "Đặt bàn có khoản trả trước cần đối soát." });

                if (!withRefund && request.NoShow && orders.All(o=>!o.PaymentTime.HasValue) &&
                    await VnpayRefundService.HasBookingStoreAsync(_context))
                {
                    var basis=orders.Where(o=>o.VoidReason==reason && o.VoidedAtUtc.HasValue).Sum(o=>(long)o.AmountAfterPromotion);
                    _context.Add(new BookingRefundObligation { BookingId=booking.IdBooking, NoShow=true,
                        Basis=basis, Fee=BookingRefundPreview.FeeFor(basis) });
                }
                var refreshTable = !TableAvailability.ReservationExpired(booking);
                if (refreshTable && booking.IdTable is int tableId)
                {
                    if (_context.Database.IsSqlServer())
                        await _context.Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT [IdTable] FROM [tblTables] WITH (UPDLOCK, HOLDLOCK) WHERE [IdTable] = {tableId}");
                    var table = await _context.tblTables.Include(t => t.Area).SingleOrDefaultAsync(t => t.IdTable == tableId);
                    if (table?.Area?.IdBranch != branchId)
                        return Conflict(new { success = false, message = "Cần đối soát chi nhánh của bàn trước khi huỷ đặt bàn." });


                }

                booking.isActive = false;
                booking.IdStatus = cancelledStatusId;
                if(refreshTable && booking.IdTable is int cancelledTable)await TableAvailability.RefreshAsync(_context,cancelledTable);
                foreach (var cancelledOrder in orders)
                    await new PromotionUsageService(_context, _settlement).ReleaseAsync(cancelledOrder.IdOrder);
                _context.BookingCancellations.Add(new BookingCancellation
                {
                    BookingId = booking.IdBooking,
                    CancelledByUserId = userId,
                    CancelledAtUtc = orders.Where(o => !o.PaymentTime.HasValue && o.VoidReason == reason).Select(o => o.VoidedAtUtc).FirstOrDefault() ?? DateTime.UtcNow,
                    Reason = reason
                });
                await new BookingWorkflowJournal(_context).EnqueueAsync(booking, BookingEmailEvent.Cancellation, null, false);
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (OrderValueException ex) { return Conflict(new { success=false, message=ex.Message }); }
            catch (Exception ex) when (ex is DbUpdateException or System.Data.Common.DbException or InvalidOperationException)
            {
                _logger.LogError(ex, "Không thể huỷ đặt bàn {BookingId}", request.BookingId);
                return StatusCode(503, new { success = false, message = "Chưa thể huỷ đặt bàn. Vui lòng tải lại để kiểm tra trạng thái." });
            }
            finally { _context.LedgerCustomerCancellationOrderIds.Clear(); }

            // Cancellation email is delivered exclusively through the committed Outbox.
            if (!string.IsNullOrWhiteSpace(request.RefundPreview) || request.RestaurantCancel ||
                request.ReasonKind!=null)
                return RedirectToAction(nameof(Details), new { id=request.BookingId });
            return Json(new { success = true });
        }

        [HttpGet]
        public async Task<IActionResult> History(string tab = "all", int? branchId = null, string? search = null, DateTime? date = null, int pageSize = 10, int page = 1)
        {
            if (!ModelState.IsValid) return BadRequest();
            tab = string.IsNullOrWhiteSpace(tab) ? "all" : tab.ToLowerInvariant();
            if (!new[] { "all", "pending", "serving", "completed", "cancelled" }.Contains(tab)) tab = "all";
            if (!new[] { 5, 10, 25, 50, 500 }.Contains(pageSize)) pageSize = 10;
            var targetDate = date?.Date;

            var readableBranches = ReadableBranches();
            if (!await readableBranches.AnyAsync(b => !branchId.HasValue || b.IdBranch == branchId)) return Forbid();
            var historyQuery = BookingBranchAccess.ReadableBookingHistory(_context, readableBranches)
                .Include(b => b.Cancellation).ThenInclude(c => c!.CancelledByUser)
                .Include(b => b.Customer)
                .Include(b => b.Branch)
                .Include(b => b.Table)
                .Include(b => b.Status)
                .Include(b => b.tblOrder)
                    .ThenInclude(o => o.Cancellations)
                        .ThenInclude(c => c.CancelledByUser)
                .Where(b => !b.isActive ||
                            (b.IdStatus.HasValue && (b.IdStatus.Value == 3 || b.IdStatus.Value == 4)) ||
                            b.BookingDate < BookingSchedule.VietnamNow.Date);

            if (branchId.HasValue)
            {
                historyQuery = historyQuery.Where(b => b.IdBranch == branchId.Value);
            }

            if (targetDate.HasValue)
            {
                historyQuery = historyQuery.Where(b => b.BookingDate >= targetDate.Value && b.BookingDate < targetDate.Value.AddDays(1));
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLowerInvariant(); int.TryParse(term.TrimStart('#'), out var bookingSearchId);
                historyQuery = historyQuery.Where(b => b.IdBooking == bookingSearchId ||
                    (b.Customer != null && ((b.Customer.FullName != null && b.Customer.FullName.ToLower().Contains(term)) || (b.Customer.PhoneNumber != null && b.Customer.PhoneNumber.Contains(term)))) ||
                    (b.Table != null && b.Table.TableName != null && b.Table.TableName.ToLower().Contains(term)) ||
                    (b.Branch != null && b.Branch.BranchName != null && b.Branch.BranchName.ToLower().Contains(term)) ||
                    (b.Note != null && b.Note.ToLower().Contains(term)) ||
                    (b.Cancellation != null && b.Cancellation.Reason != null && b.Cancellation.Reason.ToLower().Contains(term)) ||
                    b.tblOrder.Any(o => o.Cancellations.Any(c => c.Description != null && c.Description.ToLower().Contains(term))));
            }
            var historyCounters = new Dictionary<string,int> { ["all"] = await historyQuery.CountAsync(),
                ["pending"] = await historyQuery.CountAsync(b => b.IdStatus == 1), ["serving"] = await historyQuery.CountAsync(b => b.IdStatus == 2),
                ["completed"] = await historyQuery.CountAsync(b => b.IdStatus == 4), ["cancelled"] = await historyQuery.CountAsync(b => b.IdStatus == 3) };
            if (tab != "all") { var filterStatus = tab switch { "pending" => 1, "serving" => 2, "completed" => 4, _ => 3 }; historyQuery = historyQuery.Where(b => b.IdStatus == filterStatus); }
            var filteredCount = await historyQuery.CountAsync(); var totalHistoryPages = Math.Max(1, (filteredCount + pageSize - 1) / pageSize); page = Math.Clamp(page, 1, totalHistoryPages);

            var bookings = await historyQuery
                .OrderByDescending(b => b.BookingDate)
                .ThenByDescending(b => b.IdBooking)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .ToListAsync();

            var bookingIds = bookings.Select(b => b.IdBooking).ToList();
            var bookingOrders = await BuildBookingOrderIdsAsync(bookingIds);
            var orderLookup = await BuildOrderLookupAsync(bookingOrders.Values.Where(ids => ids.Count == 1).Select(ids => ids[0]).ToList());

            var cards = bookings.Select(b =>
            {
                var statusId = b.IdStatus ?? 1;
                var statusName = BookingReadModels.State(b);
                var badgeClass = BookingStatusHelper.GetBadgeClass(statusName);
                var statusKey = BookingStatusHelper.GetStatusKey(statusId);
                var bookingAudit = BuildBookingCancellationAudit(b);

                var ids = bookingOrders.GetValueOrDefault(b.IdBooking);
                var selectedOrder = ids?.Count == 1 ? b.tblOrder?.SingleOrDefault(o => o.IdOrder == ids[0]) : null;

                return new BookingCardViewModel
                {
                    OrderId = selectedOrder?.IdOrder,
                    HasAmbiguousOrders = ids?.Count > 1,
                    Id = b.IdBooking,
                    CustomerName = b.Customer?.FullName ?? "Khách lẻ",
                    CustomerPhone = b.Customer?.PhoneNumber ?? string.Empty,
                    BranchId = b.IdBranch,
                    BranchName = b.Branch?.BranchName,
                    TableName = b.Table?.TableName,
                    TableId = b.IdTable,
                    BookingDate = b.BookingDate,
                    TimeSlot = b.TimeSlot ?? string.Empty,
                    Guests = b.NumberGuests,
                    Note = b.Note,
                    StatusId = statusId,
                    StatusName = statusName,
                    StatusBadgeClass = badgeClass,
                    StatusKey = statusKey,
                    HasOrder = selectedOrder != null && orderLookup.ContainsKey(selectedOrder.IdOrder),
                    OrderItems = selectedOrder != null && orderLookup.TryGetValue(selectedOrder.IdOrder, out var items) ? items : new List<BookingOrderItemViewModel>(),
                    BookingCancellationAudit = bookingAudit,
                    OrderCancellationHistory = BuildOrderCancellationHistory(b),
                    CancelledAt = bookingAudit?.CancelledAtLocal,
                    CancellationReason = bookingAudit?.Reason,
                    CancelledByName = bookingAudit?.ActorName,
                    LastUpdateTime = selectedOrder?.PaymentTime ?? selectedOrder?.OrderDate
                };
            }).ToList();

            var branches = await readableBranches
                .OrderBy(b => b.BranchName)
                .Select(b => new SelectOption
                {
                    Id = b.IdBranch,
                    Name = string.IsNullOrWhiteSpace(b.BranchName) ? $"Chi nhánh #{b.IdBranch}" : b.BranchName!
                })
                .ToListAsync();

            var model = new BookingHistoryViewModel
            {
                FilteredBookingCount = filteredCount, Page = page, TotalPages = totalHistoryPages,
                Bookings = cards,
                ActiveTab = tab,
                TabCounters = historyCounters,
                Branches = branches,
                PageSize = pageSize,
                SearchTerm = search,
                SelectedBranchId = branchId,
                SelectedDate = targetDate,
                Title = "Lịch sử đặt bàn",
                Description = "Lịch sử và các lịch hẹn quá ngày cần xử lý; không tự đổi trạng thái."
            };

            return View(model);
        }

        private async Task<BookingRefundPreview?> RefundPreviewAsync(tblBooking booking, IReadOnlyCollection<tblOrder> orders)
        {
            var services = HttpContext.RequestServices;
            if (!_context.Database.IsSqlServer() ||
                !await BookingBranchAccess.ReadableBookingHistory(_context,ReadableBranches()).AnyAsync(b=>b.IdBooking==booking.IdBooking)) return null;
            return await services.GetRequiredService<VnpayRefundService>().PreviewBookingAsync(User, booking, orders,
                services.GetService<VnpayPaymentService>()?.SandboxDemoEnabled == true);
        }

        [HttpGet]
        public async Task<IActionResult> Details(int id, string? returnUrl = null, int? orderId = null)
        {
            if (!ModelState.IsValid) return BadRequest();
            int? selectedOrderId;
            var bookings = BookingBranchAccess.ReadableBookingHistory(_context, ReadableBranches());
            var readableOrders = _context.tblOrder.Where(o => bookings.Any(b => b.IdBooking == o.IdBooking));
            try { selectedOrderId = !orderId.HasValue && await readableOrders.CountAsync(o => o.IdBooking == id) > 1
                    ? null : await BookingOrderIdentity.ResolveAsync(readableOrders, id, orderId); }
            catch (BookingOrderIdentityException ex) { return IdentityError(ex); }
            var booking = await bookings
                .Include(b => b.Cancellation).ThenInclude(c => c!.CancelledByUser)
                .Include(b => b.Customer)
                .Include(b => b.Branch)
                .Include(b => b.Table)
                    .ThenInclude(t => t!.Area)
                .Include(b => b.Table)
                    .ThenInclude(t => t!.Type)
                .Include(b => b.Table)
                    .ThenInclude(t => t!.Status)
                .Include(b => b.Status)
                .Include(b => b.tblOrder)
                    .ThenInclude(o => o.tblOrder_detail)
                        .ThenInclude(d => d.MenuItem)
                .Include(b => b.tblOrder)
                    .ThenInclude(o => o.Cancellations)
                        .ThenInclude(c => c.CancelledByUser)
                .FirstOrDefaultAsync(b => b.IdBooking == id);

            if (booking == null) return NotFound();

            var selectedOrder = booking.tblOrder.SingleOrDefault(o => o.IdOrder == selectedOrderId);
            var bookingReadCards = await BookingReadModels.OrdersAsync(_context, _settlement, [booking]);
            ViewBag.AllBookingOrders = bookingReadCards;
            ViewData["CanEditBooking"] = await CanEditBookingsAsync() &&
                (await StaffBookingEdit.EligibleAsync(_context, EditScope().Where(b => b.IdBooking == id))).Contains(id);
            ViewBag.CanCancelBooking = (BookingCancellationPolicy.CanRequest(booking, false, BookingSchedule.VietnamNow) ||
                BookingCancellationPolicy.CanRequest(booking, true, BookingSchedule.VietnamNow, HttpContext.RequestServices.GetRequiredService<IConfiguration>())) &&
                await GetBranchActorAsync(booking.Branch, BookingBranchOperation.Cancel) != null &&
                bookingReadCards.All(o => o.Readiness is OrderReadiness.Open or OrderReadiness.Paid or OrderReadiness.Voided) &&
                await BookingCancellationPolicy.FinanciallyAllowedAsync(_context, booking.IdBooking);
            if (BookingCancellationPolicy.CanRequest(booking, false, BookingSchedule.VietnamNow) &&
                await GetBranchActorAsync(booking.Branch, BookingBranchOperation.Cancel) != null)
            {
                ViewBag.CanNoShow = BookingCancellationPolicy.CanRequest(booking, true, BookingSchedule.VietnamNow,
                    HttpContext.RequestServices.GetRequiredService<IConfiguration>());
                if (bookingReadCards.Any(c => c.Readiness is OrderReadiness.Paid or OrderReadiness.Pending) &&
                    bookingReadCards.All(c => c.Warning == null))
                {
                    ViewBag.DemoRefund = await RefundPreviewAsync(booking, booking.tblOrder.ToArray());
                    if (booking.tblOrder.Any(o=>o.PaymentTime.HasValue && o.PaymentMethod is BookingFinancialEvidence.Cash or "Điểm thành viên"))
                        ViewBag.CanCancelBooking = false;
                }
            }
            if (booking.IdStatus == 3 && await VnpayRefundService.HasBookingStoreAsync(_context))
                ViewBag.RefundJournal = await _context.Set<BookingRefundObligation>().AsNoTracking().SingleOrDefaultAsync(x=>x.BookingId==id);
            if (selectedOrderId.HasValue && selectedOrder == null) return NotFound();

            var orderItems = selectedOrder?.tblOrder_detail?
                .Select(d => new BookingOrderItemViewModel
                {
                    Id = d.Id,
                    ItemName = d.DisplayName + (d.IdCombo.HasValue ? " (" + d.ComponentSummary + ")" : ""),
                    Quantity = d.Quantity ?? 0,
                    Price = d.PriceSale, OriginalPrice = d.OriginalPrice, Amount = d.Amount
                })
                .ToList() ?? new List<BookingOrderItemViewModel>();

            var bookingAudit = BuildBookingCancellationAudit(booking);
            var orderCancellationHistory = BuildOrderCancellationHistory(booking);

            var statusId = booking.IdStatus ?? 1;
            var statusName = booking.Status?.StatusName ?? BookingStatusHelper.GetStatusName(statusId);

            var bookingCard = new BookingCardViewModel
            {
                Id = booking.IdBooking,
                OrderId = selectedOrderId,
                CustomerName = booking.Customer?.FullName ?? "Khách lẻ",
                CustomerPhone = booking.Customer?.PhoneNumber ?? booking.Email ?? string.Empty,
                BranchId = booking.IdBranch,
                BranchName = booking.Branch?.BranchName,
                TableName = booking.Table?.TableName,
                TableId = booking.IdTable,
                BookingDate = booking.BookingDate,
                TimeSlot = booking.TimeSlot ?? string.Empty,
                Guests = booking.NumberGuests,
                Note = booking.Note,
                StatusId = statusId,
                StatusName = statusName,
                StatusBadgeClass = BookingStatusHelper.GetBadgeClass(statusName),
                StatusKey = BookingStatusHelper.GetStatusKey(statusId),
                HasOrder = selectedOrder != null,
                OrderItems = orderItems,
                BookingCancellationAudit = bookingAudit,
                OrderCancellationHistory = orderCancellationHistory,
                CancelledAt = bookingAudit?.CancelledAtLocal,
                CancellationReason = bookingAudit?.Reason,
                CancelledByName = bookingAudit?.ActorName,
                LastUpdateTime = selectedOrder?.PaymentTime ?? selectedOrder?.TimeOut ?? selectedOrder?.TimeIn
            };

            var timeline = new List<BookingTimelineEntry>
            {
                new()
                {
                    Title = "Lịch hẹn đặt bàn",
                    Description = $"{(booking.NumberGuests ?? 0)} khách · {booking.TimeSlot ?? "Không rõ khung giờ"}",
                    Time = BookingSchedule.Appointment(booking.BookingDate, booking.TimeSlot),
                    Icon = "bi-calendar-event",
                    StatusClass = "text-primary"
                }
            };

            if (booking.IdTable.HasValue)
            {
                timeline.Add(new BookingTimelineEntry
                {
                    Title = "Xếp bàn",
                    Description = booking.Table?.TableName ?? $"Bàn #{booking.IdTable}",
                    Time = booking.BookingDate,
                    Icon = "bi-diagram-3",
                    StatusClass = "text-info"
                });
            }

            if (selectedOrder?.TimeIn.HasValue == true || booking.ServiceStartedAtUtc.HasValue)
            {
                timeline.Add(new BookingTimelineEntry
                {
                    Title = "Khách nhận bàn",
                    Description = "Thời điểm bắt đầu phục vụ đã ghi nhận",
                    Time = BookingStartedLocalTime(booking) ?? selectedOrder?.TimeIn,
                    Icon = "bi-person-check",
                    StatusClass = "text-success"
                });
            }

            var serviceEnd = BookingFinishedLocalTime(booking) ?? selectedOrder?.TimeOut;
            if (serviceEnd.HasValue)
            {
                timeline.Add(new BookingTimelineEntry
                {
                    Title = "Khách trả bàn",
                    Description = $"Rời lúc {serviceEnd:HH:mm}",
                    Time = serviceEnd,
                    Icon = "bi-door-open",
                    StatusClass = "text-muted"
                });
            }

            if (selectedOrder?.PaymentTime.HasValue == true)
            {
                timeline.Add(new BookingTimelineEntry
                {
                    Title = bookingReadCards.Any(o => o.Id == selectedOrder.IdOrder && o.Readiness == OrderReadiness.Paid)
                        ? "Hoàn tất thanh toán đã xác minh" : "Dấu thời gian thanh toán — cần đối soát",
                    Description = selectedOrder.TotalAmount.HasValue
                        ? $"Tiền món ghi trên đơn {selectedOrder.TotalAmount.Value:N0} ₫ (trước giảm điểm)"
                        : "Đã ghi nhận thanh toán",
                    Time = selectedOrder.PaymentTime,
                    Icon = "bi-credit-card",
                    StatusClass = "text-success"
                });
            }

            foreach (var cancellation in orderCancellationHistory)
            {
                timeline.Add(new BookingTimelineEntry
                {
                    Title = cancellation.Label,
                    Description = $"{cancellation.ActorDisplay} · {cancellation.ReasonDisplay}",
                    Time = cancellation.CancelledAt,
                    CancellationSource = CancellationEventSource.Order,
                    SourceOrderId = cancellation.OrderId,
                    Icon = "bi-x-circle",
                    StatusClass = "text-danger"
                });
            }

            if (bookingAudit != null)
            {
                timeline.Add(new BookingTimelineEntry
                {
                    Title = $"Hủy Booking #{bookingAudit.BookingId}",
                    Description = $"{bookingAudit.ActorDisplay} · {bookingAudit.ReasonDisplay}",
                    Time = bookingAudit.CancelledAtLocal,
                    CancellationSource = CancellationEventSource.Booking,
                    Icon = "bi-x-circle",
                    StatusClass = "text-danger"
                });
            }

            timeline = timeline
                .OrderBy(t => t.Time ?? DateTime.MinValue)
                .ToList();

            var payment = new BookingPaymentSummary
            {
                OrderId = selectedOrder?.IdOrder,
                Subtotal = selectedOrder?.TotalAmount ?? 0,
                PaymentMethod = selectedOrder?.PaymentMethod,
                PaymentTime = selectedOrder?.PaymentTime,
                TimeIn = BookingStartedLocalTime(booking) ?? selectedOrder?.TimeIn,
                TimeOut = BookingFinishedLocalTime(booking) ?? selectedOrder?.TimeOut,
                Notes = selectedOrder?.Notes,
                AmountPaid = null, // Money projection below distinguishes recorded money from goods/preview.
                Money = selectedOrder != null ? await OrderMoneyDisplay.BuildAsync(_context, _settlement, selectedOrder) : new()
            };

            var customerSnapshot = new BookingCustomerSnapshot
            {
                Name = booking.Customer?.FullName ?? "Khách lẻ",
                Phone = booking.Customer?.PhoneNumber ?? booking.Email,
                Email = booking.Customer?.Email ?? booking.Email,
                Address = booking.Customer?.Address
            };

            if (booking.IdCustomer.HasValue)
            {
                customerSnapshot.TotalBookings = await bookings
                    .CountAsync(b => b.IdCustomer == booking.IdCustomer);

                customerSnapshot.LastBookingDate = await bookings
                    .Where(b => b.IdCustomer == booking.IdCustomer && b.IdBooking != booking.IdBooking)
                    .OrderByDescending(b => b.BookingDate)
                    .Select(b => (DateTime?)b.BookingDate)
                    .FirstOrDefaultAsync();
            }

            var branchSnapshot = new BookingBranchSnapshot
            {
                Id = booking.IdBranch,
                Name = booking.Branch?.BranchName,
                Address = booking.Branch?.Address,
                Phone = booking.Branch?.PhoneNumber,
                Email = booking.Branch?.Email
            };

            var tableSnapshot = new BookingTableSnapshot
            {
                Id = booking.Table?.IdTable,
                Name = booking.Table?.TableName,
                Area = booking.Table?.Area?.AreaName,
                Type = booking.Table?.Type?.TypeName,
                MaxSeats = booking.Table?.Type?.MaxSeats,
                StatusName = booking.Table?.Status?.StatusName
            };

            var safeReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : Url.Action(nameof(Index));

            var viewModel = new BookingDetailViewModel
            {
                Booking = bookingCard,
                Customer = customerSnapshot,
                Branch = branchSnapshot,
                Table = tableSnapshot,
                OrderItems = orderItems,
                Payment = payment,
                Timeline = timeline,
                ReturnUrl = safeReturnUrl
            };

            return View(viewModel);
        }

        [HttpGet]
        public async Task<IActionResult> AvailableTables(DateTime date, string timeSlot, int? branchId, int? bookingId, int? minSeats)
        {
            if (!ModelState.IsValid) return BadRequest();
            var branches = ReadableBranches();
            if (branchId.HasValue) branches = branches.Where(b => b.IdBranch == branchId);
            if (!await branches.AnyAsync()) return Forbid();
            var seating=false;
            if (bookingId.HasValue)
            {
                var target = await ReadableBookings(branches).Where(b => b.IdBooking == bookingId)
                    .Select(b => new{b.IdBranch,b.BookingDate,b.TimeSlot,b.NumberGuests,b.IdStatus,b.IdTable,b.ServiceStartedAtUtc}).SingleOrDefaultAsync();
                if (target?.IdBranch == null) return NotFound();
                if(TableAvailability.ReservationExpired(new tblBooking{IdStatus=target.IdStatus,BookingDate=target.BookingDate,TimeSlot=target.TimeSlot,ServiceStartedAtUtc=target.ServiceStartedAtUtc}))
                    return Json(Array.Empty<object>());
                branches = branches.Where(b => b.IdBranch == target.IdBranch);
                date=target.BookingDate;timeSlot=target.TimeSlot??"";minSeats=target.NumberGuests;
                seating=target.IdStatus==2||target.ServiceStartedAtUtc.HasValue;
            }
            var normalizedTimeSlot = (timeSlot ?? string.Empty).Trim();
            var tablesQuery = _context.tblTables
                .Include(t => t.Area)
                .Include(t => t.Type)
                .Where(t => t.isActive && t.Area != null && branches.Any(b => b.IdBranch == t.Area.IdBranch));

            if (minSeats.HasValue)
            {
                var requiredSeats = minSeats.Value;
                tablesQuery = tablesQuery.Where(t =>
                    t.Type == null ||
                    !t.Type.MaxSeats.HasValue ||
                    t.Type.MaxSeats.Value >= requiredSeats);
            }

            var tables = await tablesQuery.Where(t=>t.Area!.isActive&&t.Area.Branch!.IsActive).ToListAsync();
            var tableIds = tables.Select(t => t.IdTable).ToArray();
            var occupying = await TableAvailability.ReadAsync(_context,tableIds);
            var occupancy = occupying.ToLookup(b => b.IdTable!.Value);
            var result = new List<object>();

            foreach (var table in tables)
            {
                if (TableAvailability.Fits(occupancy[table.IdTable],date,normalizedTimeSlot,bookingId,seating))
                {
                    result.Add(new
                    {
                        id = table.IdTable,
                        name = table.TableName ?? $"Bàn #{table.IdTable}",
                        area = table.Area?.AreaName,
                        branchId = table.Area?.IdBranch,
                        seats = table.Type?.MaxSeats
                    });
                }
            }

            return Json(result);
        }

        [HttpGet]
        public async Task<IActionResult> CurrentOrder(int? bookingId = null, int? orderId = null)
        {
            if (!ModelState.IsValid) return BadRequest();
            var bookings = ReadableBookings(ReadableBranches());
            var readableOrders = _context.tblOrder.Where(o => bookings.Any(b => b.IdBooking == o.IdBooking));
            int? selectedOrderId;
            try { selectedOrderId = await BookingOrderIdentity.ResolveAsync(readableOrders, bookingId, orderId); }
            catch (BookingOrderIdentityException ex) { return IdentityError(ex); }
            var order = selectedOrderId.HasValue ? await readableOrders.AsNoTracking()
                .Include(o => o.tblOrder_detail).SingleOrDefaultAsync(o => o.IdOrder == selectedOrderId) : null;
            if (selectedOrderId.HasValue && (order == null || (bookingId.HasValue && order.IdBooking != bookingId))) return NotFound();
            bookingId ??= order?.IdBooking;
            var booking = await bookings.AsNoTracking()
                .Include(b => b.Customer)
                .Include(b => b.Branch)
                .Include(b => b.Table)
                    .ThenInclude(t => t!.Type)
                .Include(b => b.Table)
                    .ThenInclude(t => t!.Area)
                .Include(b => b.Status)
                .FirstOrDefaultAsync(b => b.IdBooking == bookingId);

            if (booking == null) return NotFound();

            var orderLookup = await BuildOrderLookupAsync(selectedOrderId.HasValue ? new() { selectedOrderId.Value } : new());
            var orderItems = selectedOrderId.HasValue && orderLookup.TryGetValue(selectedOrderId.Value, out var items)
                ? items
                : new List<BookingOrderItemViewModel>();

            var currentStatusId = booking.IdStatus ?? 1;
            var lifecycle = BookingOrderGuards.GetBookingLifecycle(booking);
            var currentStatusName = lifecycle == BookingLifecycle.Unknown
                ? "Chưa xác minh" : booking.Status?.StatusName ?? BookingStatusHelper.GetStatusName(currentStatusId);

            var bookingCard = new BookingCardViewModel
            {
                Id = booking.IdBooking,
                OrderId = selectedOrderId,
                CustomerName = booking.Customer?.FullName ?? "Khách lẻ",
                CustomerPhone = booking.Customer?.PhoneNumber ?? string.Empty,
                BranchId = booking.IdBranch,
                BranchName = booking.Branch?.BranchName,
                TableName = booking.Table?.TableName,
                TableId = booking.IdTable,
                BookingDate = booking.BookingDate,
                TimeSlot = booking.TimeSlot ?? string.Empty,
                Guests = booking.NumberGuests,
                Note = booking.Note,
                StatusId = currentStatusId,
                StatusName = currentStatusName,
                StatusBadgeClass = BookingStatusHelper.GetBadgeClass(currentStatusName),
                HasOrder = order != null,
                OrderItems = orderItems
            };

            var menuItems = await _context.tblMenuItem
                .Where(m => m.IsActive)
                .OrderBy(m => m.Title)
                .Select(m => new SelectOption
                {
                    Id = m.IdMenuItem,
                    Name = m.Title ?? $"Món #{m.IdMenuItem}"
                })
                .ToListAsync();

            menuItems.AddRange((await new ComboCatalog(_context).Available(booking.IdBranch,OrderType.DineIn).ToListAsync())
                .Select(c=>new SelectOption{Id=-c.IdCombo,Name="Combo: "+c.Name}));
            var orders = await readableOrders.AsNoTracking().Where(o => o.IdBooking == booking.IdBooking)
                .Include(o => o.tblOrder_detail).ToListAsync();
            var orderCount = orders.Count;
            var evidence = await BookingFinancialEvidence.ReadAsync(_context, _settlement, booking, orders);
            var noPrepayment = booking.PrePayment.GetValueOrDefault() == 0;
            var tableReady = booking.Table?.isActive == true && booking.Table.Area?.IdBranch == booking.IdBranch;
            var canCreateOrders = await GetBranchActorAsync(booking.Branch, BookingBranchOperation.CreateOrder) != null;
            var canWriteOrders = await CanWriteBookingOrdersAsync(booking);
            var canCheckIn = await GetBranchActorAsync(booking.Branch, BookingBranchOperation.CheckIn) != null;
            var editBlockedReason = await OrderItemEditGuard.BlockReasonAsync(_context, _settlement, booking, order, orderCount);
            if (!canWriteOrders) editBlockedReason ??= "Bạn không có quyền chỉnh đơn tại chi nhánh này.";
            var canVoid = order != null && !order.HasVoidMarker && OrderVoidPolicy.HasDraftShape(order) &&
                await GetVoidActorAsync(booking) != null &&
                evidence.TryGetValue(order.IdOrder, out var voidEvidence) && OrderVoidPolicy.CanVoid(booking, order, voidEvidence);
            var canSettle = order != null && noPrepayment && !booking.ServiceEndedAtUtc.HasValue &&
                evidence.TryGetValue(order.IdOrder, out var cashEvidence) && BookingOrderGuards.CanEditOrder(lifecycle, cashEvidence) &&
                await GetBranchActorAsync(booking.Branch, BookingBranchOperation.SettleOrder) != null;
            var viewModel = new BookingInProgressViewModel
            {
                OrderId = selectedOrderId,
                Money = order != null ? await OrderMoneyDisplay.BuildAsync(_context, _settlement, order) : new(),
                Booking = bookingCard,
                MenuItems = menuItems,
                TimeIn = BookingStartedLocalTime(booking) ?? order?.TimeIn,
                TimeOut = BookingFinishedLocalTime(booking) ?? order?.TimeOut,
                CanEditItems = editBlockedReason == null,
                OrderStates = evidence.ToDictionary(entry => entry.Key, entry => BookingOrderGuards.GetOrderReadiness(entry.Value)),
                CanSettleOrder = canSettle,
                CanFinishBooking = tableReady && !booking.ServiceEndedAtUtc.HasValue && !booking.FinishedByUserId.HasValue &&
                    BookingOrderGuards.CanFinishBooking(new(lifecycle, null, null), evidence.Values, noPrepayment) &&
                    await GetBranchActorAsync(booking.Branch, BookingBranchOperation.FinishBooking) != null,
                IsVoided = order?.HasVoidMarker == true,
                CanVoidOrder = canVoid,
                VoidReason = order?.VoidReason,
                CanCreateAdditionalOrder = canCreateOrders && (!booking.IdTable.HasValue || tableReady) && !booking.ServiceEndedAtUtc.HasValue &&
                    BookingOrderGuards.CanCreateAdditionalOrder(new(lifecycle, null, null), evidence.Values, noPrepayment),
                ItemEditBlockedReason = editBlockedReason,
                IsClosed = !BookingOrderGuards.CanEditBooking(lifecycle) || booking.ServiceEndedAtUtc.HasValue || order?.TimeOut.HasValue == true,
                CanCheckIn = canCheckIn && orderCount <= 1 && lifecycle == BookingLifecycle.Reserved &&
                    TableAvailability.CanCheckIn(booking) && order?.TimeOut == null && order?.TimeIn == null && tableReady,
                ReturnUrl = Url.Action(nameof(Index), new { date = booking.BookingDate.ToString("yyyy-MM-dd"), branchId = booking.IdBranch })
            };

            if (order != null)
            {
                // Both were loaded AsNoTracking; supply the exact authorized Booking to the picker/guards.
                order.Booking = booking;
                ViewBag.PromotionPicker = await new OrderPromotionService(_context, _settlement).PickerAsync(order, isAdmin: true);
                viewModel.TenderHistory = await TenderReadModels.SummaryAsync(_context, order, DateTime.UtcNow);
                var demoGate = HttpContext.RequestServices.GetService<PaymentDemoGate>();
                viewModel.CanOpenDemoPayments = demoGate?.Allows(_context) == true &&
                    await new AccessControl(_context, HttpContext.RequestServices.GetRequiredService<IConfiguration>()).RouteAsync(User, "PaymentDesk", "Index");
                if (order.Promotion != null && !((OrderPromotionPickerViewModel)ViewBag.PromotionPicker).SchemaReady)
                {
                    viewModel.CanSettleOrder = false;
                    viewModel.CanEditItems = false;
                    viewModel.ItemEditBlockedReason = PromotionSchema.UnavailableMessage;
                }
                ((OrderPromotionPickerViewModel)ViewBag.PromotionPicker).CanEdit &= await CanWriteBookingOrdersAsync(booking, "ApplyPromotion");
            }
            return View(viewModel);
        }

        [HttpGet]
        public async Task<IActionResult> Invoice(int? bookingId = null, bool autoPrint = false, int? orderId = null)
        {
            if (!ModelState.IsValid) return BadRequest();
            var bookings = ReadableBookings(ReadableBranches());
            var readableOrders = _context.tblOrder.Where(o => bookings.Any(b => b.IdBooking == o.IdBooking));
            int? selectedOrderId;
            try { selectedOrderId = await BookingOrderIdentity.ResolveAsync(readableOrders, bookingId, orderId); }
            catch (BookingOrderIdentityException ex) { return IdentityError(ex); }
            if (!selectedOrderId.HasValue) return NotFound();
            var order = await readableOrders.AsNoTracking()
                .Include(o => o.Booking)
                    .ThenInclude(b => b.Customer)
                .Include(o => o.Booking)
                    .ThenInclude(b => b.Branch)
                .Include(o => o.Booking)
                    .ThenInclude(b => b.Table)
                .Include(o => o.Booking)
                    .ThenInclude(b => b.Status)
                .Include(o => o.tblOrder_detail)
                    .ThenInclude(d => d.MenuItem)
                .SingleOrDefaultAsync(o => o.IdOrder == selectedOrderId && (!bookingId.HasValue || o.IdBooking == bookingId));

            if (order?.Booking == null)
            {
                TempData["BookingMessage"] = "Không tìm thấy hoá đơn cần in.";
                return RedirectToAction(nameof(Index));
            }

            var booking = order.Booking;
            var orderItems = order.tblOrder_detail
                .Select(d => new BookingOrderItemViewModel
                {
                    Id = d.Id,
                    ItemName = d.DisplayName + (d.IdCombo.HasValue ? " ("+d.ComponentSummary+")":""),
                    Quantity = d.Quantity ?? 0,
                    Price = d.PriceSale, OriginalPrice = d.OriginalPrice, Amount = d.Amount
                })
                .ToList();

            var invoiceStatusId = booking.IdStatus ?? 1;
            var invoiceStatusName = booking.Status?.StatusName ?? BookingStatusHelper.GetStatusName(invoiceStatusId);

            var bookingCard = new BookingCardViewModel
            {
                Id = booking.IdBooking,
                OrderId = order.IdOrder,
                CustomerName = booking.Customer?.FullName ?? "Khách lẻ",
                CustomerPhone = booking.Customer?.PhoneNumber ?? string.Empty,
                BranchId = booking.IdBranch,
                BranchName = booking.Branch?.BranchName,
                TableName = booking.Table?.TableName,
                TableId = booking.IdTable,
                BookingDate = booking.BookingDate,
                TimeSlot = booking.TimeSlot ?? string.Empty,
                Guests = booking.NumberGuests,
                Note = booking.Note,
                StatusId = invoiceStatusId,
                StatusName = invoiceStatusName,
                StatusBadgeClass = BookingStatusHelper.GetBadgeClass(invoiceStatusName),
                HasOrder = orderItems.Any(),
                OrderItems = orderItems
            };

            var invoiceEvidence = (await BookingFinancialEvidence.ReadAsync(_context, _settlement, booking, [order]))[order.IdOrder];
            var invoiceReadiness = BookingOrderGuards.GetOrderReadiness(invoiceEvidence);
            var viewModel = new BookingInvoiceViewModel
            {
                OrderId = order.IdOrder,
                FinancialReadiness = invoiceReadiness,
                Money = await OrderMoneyDisplay.BuildAsync(_context, _settlement, order),
                Booking = bookingCard,
                OrderItems = orderItems,
                OrderTotal = order.TotalAmount.GetValueOrDefault(),
                PaymentMethod = order.PaymentMethod,
                PaymentTime = order.PaymentTime,
                TimeIn = BookingStartedLocalTime(booking) ?? order.TimeIn,
                TimeOut = BookingFinishedLocalTime(booking) ?? order.TimeOut
            };

            ViewBag.AutoPrint = autoPrint && invoiceReadiness == OrderReadiness.Paid;

            return View(viewModel);
        }

        private async Task<bool> CanWriteBookingOrdersAsync(tblBooking booking, string action = "AddMenuItem")
        {
            var access = HttpContext.RequestServices.GetRequiredService<AccessControl>();
            return await access.RouteAsync(User, "Bookings", action) &&
                await (await access.BranchesAsync(User)).AnyAsync(b => b.IdBranch == booking.IdBranch && b.IsActive);
        }

        private async Task<bool> AllOrdersVoidedAsync(tblBooking booking)
        {
            var orders = await _context.tblOrder.AsNoTracking().Where(o => o.IdBooking == booking.IdBooking)
                .Include(o => o.tblOrder_detail).ToListAsync();
            if (orders.Any(o => !o.HasVoidMarker)) return false;
            var evidence = await BookingFinancialEvidence.ReadAsync(_context, _settlement, booking, orders);
            return evidence.Values.All(o => BookingOrderGuards.GetOrderReadiness(o) == OrderReadiness.Voided);
        }

        private static DateTime? BookingStartedLocalTime(tblBooking booking) =>
            booking.ServiceStartedAtUtc is DateTime started ? BookingSchedule.VietnamTime(started) : null;

        private static DateTime? BookingFinishedLocalTime(tblBooking booking) =>
            booking.ServiceEndedAtUtc is DateTime ended ? BookingSchedule.VietnamTime(ended) : null;

        // Read projections only. Never infer Booking audit from an Order event.
        private static BookingCancellationAuditViewModel? BuildBookingCancellationAudit(tblBooking booking)
        {
            var audit = booking.Cancellation;
            if (audit == null) return null;
            return new BookingCancellationAuditViewModel
            {
                BookingId = audit.BookingId,
                ActorId = audit.CancelledByUserId > 0 ? audit.CancelledByUserId : null,
                ActorName = audit.CancelledByUserId > 0 && audit.CancelledByUser?.IdUser == audit.CancelledByUserId
                    ? GetUserDisplayName(audit.CancelledByUser) : null,
                CancelledAtUtc = audit.CancelledAtUtc == default ? null : DateTime.SpecifyKind(audit.CancelledAtUtc, DateTimeKind.Utc),
                Reason = audit.Reason
            };
        }

        private static List<OrderCancellationHistoryViewModel> BuildOrderCancellationHistory(tblBooking booking) =>
            booking.tblOrder.SelectMany(o => o.Cancellations.Select(c => new OrderCancellationHistoryViewModel
            {
                Id = c.Id, BookingId = booking.IdBooking, OrderId = c.IdOrder, ActorId = c.CancelledBy,
                ActorName = c.CancelledBy > 0 && c.CancelledByUser?.IdUser == c.CancelledBy
                    ? GetUserDisplayName(c.CancelledByUser) : null,
                CancelledAt = c.CancelledTime, Reason = c.Description
            })).OrderByDescending(c => c.CancelledAt ?? DateTime.MinValue).ThenBy(c => c.OrderId).ThenBy(c => c.Id).ToList();

        private static string? GetUserDisplayName(tblUser? user)
        {
            if (user == null)
            {
                return null;
            }

            var parts = new[] { user.LastName, user.FirstName }
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .ToList();

            if (parts.Any())
            {
                return string.Join(" ", parts);
            }

            return string.IsNullOrWhiteSpace(user.UserName) ? null : user.UserName;
        }

        private async Task<tblOrder> SetOrderTotalsAsync(int orderId, int sale, int original)
        {
            var header = await _context.tblOrder.Include(o => o.Booking).ThenInclude(b => b.Branch)
                .SingleAsync(o => o.IdOrder == orderId);
            await _context.Entry(header).ReloadAsync();
            header.IsPristineDraft = false;
            header.TotalAmount = sale;
            header.OriginalAmount = original;
            if (header.Promotion != null)
                await new PromotionUsageService(_context, _settlement).ReleaseAsync(header.IdOrder);
            await OrderPromotionService.RequoteAfterItemsAsync(_context, header, _settlement.RedeemUnitVnd);
            return header;
        }

        private IActionResult IdentityError(BookingOrderIdentityException ex)
        {
            var body = new { success = false, message = ex.Message };
            return ex.Ambiguous ? Conflict(body) : NotFound(body);
        }

        private async Task<Dictionary<int, List<BookingOrderItemViewModel>>> BuildOrderLookupAsync(List<int> orderIds)
        {
            var lookup = new Dictionary<int, List<BookingOrderItemViewModel>>();
            if (!orderIds.Any())
            {
                return lookup;
            }

            var orderItems = await _context.tblOrder_detail.AsNoTracking()
                .Include(o => o.MenuItem)
                .Where(o => orderIds.Contains(o.IdOrder))
                .ToListAsync();

            foreach (var item in orderItems)
            {
                var orderId = item.IdOrder;
                if (!lookup.TryGetValue(orderId, out var list))
                {
                    list = new List<BookingOrderItemViewModel>();
                    lookup[orderId] = list;
                }

                list.Add(new BookingOrderItemViewModel
                {
                    Id = item.Id,
                    ItemName = item.DisplayName + (item.IdCombo.HasValue ? " ("+item.ComponentSummary+")":""),
                    Quantity = item.Quantity ?? 0,
                    Price = item.PriceSale, OriginalPrice = item.OriginalPrice, Amount = item.Amount
                });
            }

            return lookup;
        }

        // Booking list metadata only. Ambiguous collections deliberately expose no selected Order.
        private async Task<Dictionary<int, List<int>>> BuildBookingOrderIdsAsync(List<int> bookingIds)
        {
            var rows = await _context.tblOrder.AsNoTracking()
                .Where(o => o.IdBooking.HasValue && bookingIds.Contains(o.IdBooking.Value))
                .Select(o => new { o.IdBooking, o.IdOrder }).ToListAsync();
            return rows.GroupBy(o => o.IdBooking!.Value).ToDictionary(g => g.Key, g => g.Select(o => o.IdOrder).ToList());
        }

        private Task<int?> GetDefaultBookingStatusIdAsync() => Task.FromResult<int?>(1);

        private async Task<int?> GetReservedTableStatusIdAsync()
        {
            if (_reservedTableStatusId.HasValue)
            {
                return _reservedTableStatusId;
            }

            var reservedId = await _context.tblTable_status
                .Where(s => s.isActive && (s.StatusName ?? string.Empty).ToLower().Contains("đã đặt"))
                .Select(s => (int?)s.IdStatus)
                .FirstOrDefaultAsync();

            _reservedTableStatusId = reservedId;
            return _reservedTableStatusId;
        }

        private async Task<int?> GetAvailableTableStatusIdAsync()
        {
            if (_availableTableStatusId.HasValue)
            {
                return _availableTableStatusId;
            }

            var availableId = await _context.tblTable_status
                .Where(s => s.isActive && (s.StatusName ?? string.Empty).ToLower().Contains("trống"))
                .Select(s => (int?)s.IdStatus)
                .FirstOrDefaultAsync();

            _availableTableStatusId = availableId;
            return _availableTableStatusId;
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

        private Task<int?> GetServingBookingStatusIdAsync()
        {
            _servingBookingStatusId ??= 2;
            return Task.FromResult(_servingBookingStatusId);
        }

        private Task<bool> IsTableAvailableAsync(int tableId, DateTime date, string timeSlot, int? ignoreBookingId,
            bool seating=false,int? branchId=null,int? guests=null)
            => TableAvailability.AvailableAsync(_context,tableId,date,timeSlot,ignoreBookingId,seating,branchId,guests);

    }
}
