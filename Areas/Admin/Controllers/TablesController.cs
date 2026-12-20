using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize]
    [PermissionAuthorize(PermissionKeys.TableManagement)]
    public partial class TablesController : Controller
    {
        private IQueryable<tblBranch> ScopedBranches() => KD_Restaurant.Services.BookingBranchAccess.ScopedBranches(_context,
            HttpContext.RequestServices.GetRequiredService<IConfiguration>(), User);

        private readonly KDContext _context;
        private readonly ILogger<TablesController> _logger;

        public TablesController(KDContext context, ILogger<TablesController> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task<IActionResult> Index(int? branchId = null)
        {
            var branchScope = ScopedBranches();
            if (branchId.HasValue && !await branchScope.AnyAsync(b => b.IdBranch == branchId)) return Forbid();
            var tables = await BuildTableCardsAsync();
            var statuses = await BuildStatusesAsync();
            var areas = await _context.tblArea
                .Include(a => a.Branch)
                .Where(a => a.isActive && branchScope.Any(b => b.IdBranch == a.IdBranch))
                .OrderBy(a => a.AreaName)
                .ToListAsync();
            var branches = await ScopedBranches()
                .Where(b => b.IsActive)
                .OrderBy(b => b.BranchName)
                .ToListAsync();
            var types = await _context.tblTable_type
                .OrderBy(t => t.TypeName)
                .ToListAsync();

            var viewModel = new TableManagementViewModel
            {
                Tables = tables,
                Statuses = statuses,
                Branches = BuildBranchGroups(areas, tables),
                CreateOptions = BuildCreateOptions(branches, areas, types, statuses),
                SelectedBranchId = branchId
            };

            viewModel.StatusCounters = tables
                .Where(t=>!branchId.HasValue||t.BranchId==branchId)
                .GroupBy(t => t.StatusId ?? -1)
                .ToDictionary(group => group.Key, group => group.Count());

            await LoadCatalogAsync(viewModel, branchScope);

            return View(viewModel);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateStatus(int tableId, int statusId)
        {
            await using var statusTransaction = await KD_Restaurant.Services.PaymentTransaction.BeginAsync(_context);
            var linkedBookingIds = await _context.tblBooking.Where(b=>b.CheckoutCompleted&&b.IdTable==tableId&&b.isActive).OrderBy(b=>b.IdBooking).Select(b=>b.IdBooking).ToListAsync();
            foreach(var bookingId in linkedBookingIds) await KD_Restaurant.Services.PaymentTransaction.LockBookingAsync(_context,bookingId);
            await KD_Restaurant.Services.PaymentTransaction.LockTableAsync(_context,tableId);
            var branchScope = ScopedBranches();
            var table = await _context.tblTables
                .Include(t => t.Area)
                .FirstOrDefaultAsync(t => t.IdTable == tableId && t.Area != null && branchScope.Any(b => b.IdBranch == t.Area.IdBranch));
            var status = await _context.tblTable_status.FirstOrDefaultAsync(s => s.IdStatus == statusId);

            if (table == null || status == null)
            {
                return Json(new { success = false, message = "Không tìm thấy thông tin bàn hoặc trạng thái." });
            }

            var effective=TableAvailability.EffectiveStatus(await TableAvailability.ReadAsync(_context,[tableId]));
            if(!status.isActive||statusId!=effective)
                return Conflict(new{success=false,message="Trạng thái phải khớp lịch/phục vụ thực tế. Hãy dùng xếp bàn, check-in hoặc kết thúc Booking."});
            table.IdStatus = statusId;
            if(!table.isActive)return Conflict(new{success=false,message="Bàn đã ngừng hoạt động. Hãy bật lại bằng chỉnh sửa thông tin bàn."});
            _context.tblTables.Update(table);

            try
            {
                await _context.SaveChangesAsync();
                await statusTransaction.CommitAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể cập nhật trạng thái cho bàn {TableId}", tableId);
                return Json(new { success = false, message = "Có lỗi xảy ra khi lưu thay đổi." });
            }

            var card = (await BuildTableCardsAsync(tableId)).SingleOrDefault();
            if(card==null)return Forbid();
            return Json(new
            {
                success = true,
                statusId = card.StatusId,
                statusName = card.StatusName,
                badgeClass = card.StatusBadgeClass,
                table = card
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(TableCreateRequest request)
        {
            await using var createTransaction=await PaymentTransaction.BeginAsync(_context);
            var branchScope = ScopedBranches();
            if (!ModelState.IsValid)
            {
                var errorMessage = ModelState.Values.SelectMany(v => v.Errors).FirstOrDefault()?.ErrorMessage ?? "Dữ liệu không hợp lệ.";
                return Json(new { success = false, message = errorMessage });
            }

            var area = await _context.tblArea.Include(a => a.Branch)
                .FirstOrDefaultAsync(a => a.IdArea == request.AreaId && a.isActive && a.Branch!=null && a.Branch.IsActive && branchScope.Any(b => b.IdBranch == a.IdBranch));
            if (area == null)
            {
                return Json(new { success = false, message = "Khu vực không hợp lệ hoặc đã bị khóa." });
            }

            if (request.TypeId.HasValue && !await _context.tblTable_type.AnyAsync(t => t.IdType == request.TypeId.Value && t.isActive))
            {
                return Json(new { success = false, message = "Loại bàn không tồn tại." });
            }

            if (request.StatusId.HasValue && !await _context.tblTable_status.AnyAsync(s => s.IdStatus == request.StatusId.Value))
            {
                return Json(new { success = false, message = "Trạng thái không tồn tại." });
            }

            if(request.StatusId is not (null or 1))
                return Conflict(new { success=false,message="Bàn mới phải trống. Trạng thái đặt trước/phục vụ được xác định qua phân bàn và check-in Booking." });
            if(await DuplicateTableAsync(request.TableName,area.IdBranch,0))return Conflict(new{success=false,message="Tên bàn đã tồn tại trong cơ sở này."});

            var entity = new tblTable
            {
                TableName = request.TableName.Trim(),
                IdArea = request.AreaId,
                IdType = request.TypeId,
                // A new table has no assigned/check-in Booking yet.
                IdStatus = 1,
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                isActive = request.IsActive
            };

            _context.tblTables.Add(entity);

            try
            {
                await _context.SaveChangesAsync();
                await createTransaction.CommitAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tạo bàn mới");
                return Json(new { success = false, message = "Không thể lưu bàn mới. Vui lòng thử lại." });
            }

            return Json(new
            {
                success = true,
                message = "Đã thêm bàn.", redirectUrl = Url.Action(nameof(Index),new{branchId=area.IdBranch})
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(TableEditRequest request)
        {
            if (!ModelState.IsValid)
            {
                var errorMessage = ModelState.Values.SelectMany(v => v.Errors).FirstOrDefault()?.ErrorMessage ?? "Dữ liệu không hợp lệ.";
                return Json(new { success = false, message = errorMessage });
            }

            await using var editTransaction=await PaymentTransaction.BeginAsync(_context);
            var linkedIds=await _context.tblBooking.Where(b=>b.CheckoutCompleted&&b.IdTable==request.Id&&b.isActive).OrderBy(b=>b.IdBooking).Select(b=>b.IdBooking).ToListAsync();
            foreach(var id in linkedIds)await PaymentTransaction.LockBookingAsync(_context,id);
            await PaymentTransaction.LockTableAsync(_context,request.Id);
            var branchScope = ScopedBranches();
            var table = await _context.tblTables.FirstOrDefaultAsync(t => t.IdTable == request.Id && t.Area != null && branchScope.Any(b => b.IdBranch == t.Area.IdBranch));
            if (table == null)
            {
                return Json(new { success = false, message = "Không tìm thấy bàn cần chỉnh sửa." });
            }

            var area = await _context.tblArea.Include(a => a.Branch)
                .FirstOrDefaultAsync(a => a.IdArea == request.AreaId && (a.isActive||table.IdArea==a.IdArea&&!request.IsActive) && a.Branch!=null && a.Branch.IsActive && branchScope.Any(b => b.IdBranch == a.IdBranch));
            if (area == null)
            {
                return Json(new { success = false, message = "Khu vực không hợp lệ hoặc đã bị khóa." });
            }

            if (request.TypeId.HasValue && !await _context.tblTable_type.AnyAsync(t => t.IdType == request.TypeId.Value && (t.isActive || table.IdType==t.IdType)))
            {
                return Json(new { success = false, message = "Loại bàn không tồn tại." });
            }

            if (request.StatusId.HasValue && !await _context.tblTable_status.AnyAsync(s => s.IdStatus == request.StatusId.Value))
            {
                return Json(new { success = false, message = "Trạng thái không tồn tại." });
            }

            var attached=await TableAvailability.ReadAsync(_context,[request.Id]);
            if((table.IdArea!=request.AreaId||table.IdType!=request.TypeId||!request.IsActive)&&attached.Any(b=>!TableAvailability.ReservationExpired(b)))
                return Conflict(new{success=false,message="Không đổi khu vực/loại bàn khi còn lịch hoạt động."});
            if(await DuplicateTableAsync(request.TableName,area.IdBranch,request.Id))return Conflict(new{success=false,message="Tên bàn đã tồn tại trong cơ sở này."});
            var effective=TableAvailability.EffectiveStatus(attached);
            if(request.StatusId.HasValue&&request.StatusId!=effective)
                return Conflict(new{success=false,message="Trạng thái chọn không khớp tình trạng bàn thực tế."});
            table.TableName = request.TableName.Trim();
            table.IdArea = request.AreaId;
            table.IdType = request.TypeId;
            table.IdStatus = effective;
            table.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
            table.isActive = request.IsActive;

            _context.tblTables.Update(table);

            try
            {
                await _context.SaveChangesAsync();
                await editTransaction.CommitAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể cập nhật bàn {TableId}", request.Id);
                return Json(new { success = false, message = "Không thể lưu thay đổi của bàn. Vui lòng thử lại." });
            }

            return Json(new
            {
                success = true,
                message="Đã cập nhật bàn.", redirectUrl = Url.Action(nameof(Index), new { branchId = area.IdBranch })
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateArea(AreaCreateRequest request)
        {
            await using var areaTransaction=await PaymentTransaction.BeginAsync(_context);
            if (!ModelState.IsValid)
            {
                var errorMessage = ModelState.Values.SelectMany(v => v.Errors).FirstOrDefault()?.ErrorMessage ?? "Dữ liệu không hợp lệ.";
                return Json(new { success = false, message = errorMessage });
            }

            var branch = await ScopedBranches().FirstOrDefaultAsync(b => b.IdBranch == request.BranchId && b.IsActive);
            if (branch == null)
            {
                return Json(new { success = false, message = "Cơ sở không tồn tại hoặc đã bị khóa." });
            }

            var area = new tblArea
            {
                AreaName = request.AreaName.Trim(),
                IdBranch = request.BranchId,
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                isActive = request.IsActive
            };
            if(await DuplicateAreaAsync(area.AreaName!,request.BranchId,0))return Conflict(new{success=false,message="Tên khu vực đã tồn tại trong cơ sở này."});

            _context.tblArea.Add(area);

            try
            {
                await _context.SaveChangesAsync();
                await areaTransaction.CommitAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tạo khu vực mới");
                return Json(new { success = false, message = "Không thể lưu khu vực mới. Vui lòng thử lại." });
            }

            return Json(new
            {
                success = true,
                message="Đã thêm khu vực.", redirectUrl = Url.Action(nameof(Index), new { branchId = request.BranchId })
            });
        }

        private async Task<List<TableCardViewModel>> BuildTableCardsAsync(int? onlyTableId = null)
        {
            var branchScope = ScopedBranches();
            var tables = await _context.tblTables
                .Include(t => t.Status)
                .Include(t => t.Type)
                .Include(t => t.Area)
                    .ThenInclude(a => a!.Branch)
                .Where(t => t.isActive && t.Area != null && branchScope.Any(b => b.IdBranch == t.Area.IdBranch)
                    && (!onlyTableId.HasValue||t.IdTable==onlyTableId))
                .OrderBy(t => t.TableName)
                .ToListAsync();

            var tableIds=tables.Select(t=>t.IdTable).ToArray();
            var activeBookings=await _context.tblBooking.AsNoTracking()
                .Where(b=>b.CheckoutCompleted&&b.IdTable.HasValue&&tableIds.Contains(b.IdTable.Value)&&b.isActive&&b.ServiceEndedAtUtc==null
                    &&b.IdStatus!=3&&b.IdStatus!=4&&branchScope.Any(br=>br.IdBranch==b.IdBranch))
                .Include(b=>b.Customer).ToListAsync();
            var bookingLookup=activeBookings.ToLookup(b=>b.IdTable!.Value);
            var now=BookingSchedule.VietnamNow;
            var staleIds=tables.Where(t=>t.IdStatus!=TableAvailability.EffectiveStatus(bookingLookup[t.IdTable],now)).Select(t=>t.IdTable).ToArray();
            if(staleIds.Length>0&&_context.Database.CurrentTransaction==null)
            {
                await TableAvailability.SynchronizeStoredAsync(_context,staleIds);
                // Synchronization re-reads under locks; render a fresh snapshot as well.
                activeBookings=await _context.tblBooking.AsNoTracking()
                    .Where(b=>b.CheckoutCompleted&&b.IdTable.HasValue&&tableIds.Contains(b.IdTable.Value)&&b.isActive&&b.ServiceEndedAtUtc==null&&
                        b.IdStatus!=3&&b.IdStatus!=4&&branchScope.Any(br=>br.IdBranch==b.IdBranch)).Include(b=>b.Customer).ToListAsync();
                bookingLookup=activeBookings.ToLookup(b=>b.IdTable!.Value);
                now=BookingSchedule.VietnamNow;
            }
            var cards = new List<TableCardViewModel>();
            foreach (var table in tables)
            {
                var state=TableAvailability.Describe(bookingLookup[table.IdTable],now);
                var booking=state.Booking;
                var effective=state.StatusId;

                cards.Add(new TableCardViewModel
                {
                    Id = table.IdTable,
                    TableName = string.IsNullOrWhiteSpace(table.TableName) ? $"Bàn {table.IdTable}" : table.TableName,
                    AreaId = table.IdArea,
                    AreaLabel = table.Area?.AreaName ?? "Chưa gán khu vực",
                    AreaDescription = table.Area?.Description,
                    BranchId = table.Area?.IdBranch,
                    BranchLabel = table.Area?.Branch?.BranchName,
                    TypeId = table.IdType,
                    TypeName = table.Type?.TypeName,
                    MaxSeats = table.Type?.MaxSeats,
                    StatusId = effective,
                    StatusName = TableAvailability.StatusName(effective),
                    StatusBadgeClass = TableAvailability.StatusBadge(effective),
                    Description = table.Description,
                    HasActiveBooking = booking != null,
                    CustomerName = booking?.Customer?.FullName,
                    BookingTimeFrame = booking != null ? $"{booking.BookingDate:dd/MM} · {booking.TimeSlot}" : null,
                    BookingNote = booking?.Note,
                    BookingStatusLabel = state.Upcoming ? "Lịch đặt sắp tới" : TableAvailability.StatusName(effective),
                    IsActive = table.isActive
                });
            }

            return cards;
        }

        private async Task<List<TableStatusOption>> BuildStatusesAsync()
        {
            var statuses = await _context.tblTable_status
                .Where(s => s.isActive && (s.IdStatus==1||s.IdStatus==2||s.IdStatus==3))
                .OrderBy(s => s.IdStatus)
                .ToListAsync();

            return statuses.Select(status => new TableStatusOption
            {
                Id = status.IdStatus,
                Name = TableAvailability.StatusName(status.IdStatus),
                BadgeClass = TableAvailability.StatusBadge(status.IdStatus)
            }).ToList();
        }

        private List<BranchGroupViewModel> BuildBranchGroups(List<tblArea> areas, List<TableCardViewModel> tables)
        {
            var areaIdSet = new HashSet<int>(areas.Select(a => a.IdArea));
            var tablesByArea = tables
                .Where(t => t.AreaId.HasValue)
                .GroupBy(t => t.AreaId!.Value)
                .ToDictionary(g => g.Key, g => g.OrderBy(t => t.TableName).ToList());

            var groups = areas
                .GroupBy(a => new
                {
                    a.IdBranch,
                    BranchName = string.IsNullOrWhiteSpace(a.Branch?.BranchName)
                        ? $"Chi nhánh #{a.IdBranch}"
                        : a.Branch!.BranchName
                })
                .OrderBy(g => g.Key.BranchName)
                .Select(g => new BranchGroupViewModel
                {
                    BranchId = g.Key.IdBranch,
                    BranchName = g.Key.BranchName ?? "Chi nhánh chưa đặt tên",
                    Areas = g.OrderBy(a => a.AreaName ?? $"Khu #{a.IdArea}")
                        .Select(a => new AreaGroupViewModel
                        {
                            AreaId = a.IdArea,
                            AreaName = string.IsNullOrWhiteSpace(a.AreaName) ? $"Khu #{a.IdArea}" : a.AreaName!,
                            AreaDescription = a.Description,
                            Tables = tablesByArea.TryGetValue(a.IdArea, out var areaTables)
                                ? areaTables
                                : new List<TableCardViewModel>()
                        })
                        .ToList()
                })
                .ToList();

            var orphanTables = tables
                .Where(t => !t.AreaId.HasValue || !areaIdSet.Contains(t.AreaId.Value))
                .ToList();

            if (orphanTables.Any())
            {
                foreach(var branchTables in orphanTables.GroupBy(t=>t.BranchId))
                {
                    var branch=groups.FirstOrDefault(g=>g.BranchId==branchTables.Key);
                    if(branch==null)
                    {
                        branch=new BranchGroupViewModel
                        {
                            BranchId=branchTables.Key,
                            BranchName=branchTables.First().BranchLabel??"Bàn chưa gán khu vực"
                        };
                        groups.Add(branch);
                    }
                    foreach(var areaTables in branchTables.GroupBy(t=>t.AreaId))
                        branch.Areas.Add(new AreaGroupViewModel
                        {
                            AreaId=areaTables.Key,
                            AreaName=areaTables.First().AreaLabel??"Chưa gán khu vực",
                            AreaDescription=areaTables.First().AreaDescription,
                            Tables=areaTables.OrderBy(t=>t.TableName).ToList()
                        });
                }
            }

            return groups;
        }

        private TableCreateFormOptions BuildCreateOptions(
            List<tblBranch> branches,
            List<tblArea> areas,
            List<tblTable_type> types,
            List<TableStatusOption> statuses)
        {
            var branchOptions = branches
                .OrderBy(b => b.BranchName)
                .Select(b => new SelectOption
                {
                    Id = b.IdBranch,
                    Name = string.IsNullOrWhiteSpace(b.BranchName) ? $"Chi nhánh #{b.IdBranch}" : b.BranchName!
                })
                .ToList();

            var areaOptions = areas
                .OrderBy(a => a.AreaName)
                .Select(a => new AreaOption
                {
                    Id = a.IdArea,
                    Name = string.IsNullOrWhiteSpace(a.AreaName) ? $"Khu #{a.IdArea}" : a.AreaName!,
                    BranchId = a.IdBranch
                })
                .ToList();

            var typeOptions = types
                .OrderBy(t => t.TypeName)
                .Select(t => new TableTypeOption
                {
                    Id = t.IdType,
                    Name = string.IsNullOrWhiteSpace(t.TypeName) ? $"Loại #{t.IdType}" : t.TypeName!,
                    MaxSeats = t.MaxSeats,
                    IsActive = t.isActive,
                    Description = t.Description
                })
                .ToList();

            return new TableCreateFormOptions
            {
                Branches = branchOptions,
                Areas = areaOptions,
                Types = typeOptions,
                Statuses = statuses
            };
        }

    }
}
