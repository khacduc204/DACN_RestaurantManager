using System;
using System.Linq;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Areas.Admin.Controllers
{
    [Area("Admin")]
    [Authorize]
    [PermissionAuthorize(PermissionKeys.MenuCatalog)]
    public class MenuItemController : Controller
    {
        private readonly KDContext _context;
        private readonly ILogger<MenuItemController> _logger;

        public MenuItemController(ILogger<MenuItemController> logger, KDContext context)
        {
            _context = context;
            _logger = logger;
        }

        // Hiển thị dashboard quản lý thực đơn
        public IActionResult Index(string? search, int? categoryId)
        {
            var categories = _context.tblMenuCategory
                .OrderBy(c => c.Title)
                .Select(c => new MenuCategorySummaryViewModel
                {
                    Id = c.IdCategory,
                    Title = string.IsNullOrWhiteSpace(c.Title) ? $"Danh mục #{c.IdCategory}" : c.Title!,
                    Alias = c.Alias,
                    Description = c.Description,
                    Image = c.Image,
                    IsActive = c.IsActive,
                    ItemCount = c.tblMenuItems.Count
                })
                .ToList();

            var itemsQuery = _context.tblMenuItem
                .Include(i => i.Category)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(search))
            {
                var keyword = search.Trim();
                itemsQuery = itemsQuery.Where(i =>
                    (i.Title != null && i.Title.Contains(keyword)) ||
                    (i.Description != null && i.Description.Contains(keyword)) ||
                    (i.Alias != null && i.Alias.Contains(keyword)));
            }

            if (categoryId.HasValue)
            {
                itemsQuery = itemsQuery.Where(i => i.IdCategory == categoryId.Value);
            }

            var items = itemsQuery
                .OrderByDescending(i => i.ModifiedDate ?? i.CreatedDate ?? DateTime.MinValue)
                .ThenBy(i => i.Title)
                .Select(i => new MenuItemRowViewModel
                {
                    Id = i.IdMenuItem,
                    Title = i.Title ?? $"Món #{i.IdMenuItem}",
                    Alias = i.Alias,
                    Description = i.Description,
                    CategoryName = i.Category != null && !string.IsNullOrWhiteSpace(i.Category.Title)
                        ? i.Category.Title
                        : "Chưa phân loại",
                    CategoryId = i.IdCategory,
                    Price = i.Price,
                    PriceSale = i.PriceSale,
                    Image = i.Image,
                    IsActive = i.IsActive,
                    Quantity = i.Quantity
                })
                .ToList();

            var ratings = MenuRatingService.Load(_context, items.Select(i => i.Id).ToArray());
            foreach (var row in items) row.Rating = ratings.GetValueOrDefault(row.Id);

            var totalItems = _context.tblMenuItem.Count();
            var activeItems = _context.tblMenuItem.Count(i => i.IsActive);

            var viewModel = new MenuManagementViewModel
            {
                Categories = categories,
                Items = items,
                SearchTerm = search,
                SelectedCategoryId = categoryId,
                TotalItems = totalItems,
                ActiveItems = activeItems,
                TotalCategories = categories.Count
            };

            ViewBag.CategoryFilterOptions = new SelectList(
                categories,
                nameof(MenuCategorySummaryViewModel.Id),
                nameof(MenuCategorySummaryViewModel.Title),
                categoryId);

            return View(viewModel);
        }

        private IQueryable<tblMenuItem> Eligible() => _context.tblMenuItem
            .Where(m => m.IsActive && m.Category != null && m.Category.IsActive);

        [HttpGet, Authorize(Roles = RoleNames.Admin)]
        public async Task<IActionResult> Featured()
        {
            var items = await Eligible().AsNoTracking().Include(m => m.Category)
                .OrderBy(m => m.Category!.Title).ThenBy(m => m.Title).ThenBy(m => m.IdMenuItem).ToListAsync();
            return View(new FeaturedMenuViewModel(items));
        }

        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = RoleNames.Admin)]
        public async Task<IActionResult> Featured([FromForm] int?[] slots, [FromForm] string revision)
        {
            IActionResult Reject(string message)
            {
                TempData["Error"] = message;
                return RedirectToAction(nameof(Featured));
            }
            // Six fixed fields determine order. Never bind positions or menu entities from this form.
            if (!ModelState.IsValid || slots is not { Length: 6 } || slots.Any(id => id <= 0))
                return Reject("Cần đúng 6 vị trí. Hãy để trống vị trí chưa chọn.");
            var ids = slots.OfType<int>().ToArray();
            if (ids.Distinct().Count() != ids.Length)
                return Reject("Mỗi món chỉ được chọn một lần.");

            try
            {
                await using var tx = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
                if (_context.Database.IsSqlServer())
                    await _context.Database.ExecuteSqlRawAsync(
                        "SELECT IdMenuItem FROM dbo.tblMenuItem WITH (UPDLOCK,HOLDLOCK) WHERE IsFeatured=1");
                var current = await _context.tblMenuItem.Where(m => m.IsFeatured).ToListAsync();
                if (new FeaturedMenuViewModel(current).Revision != revision)
                    return Reject("Danh sách đã thay đổi. Hãy kiểm tra lại các vị trí trước khi lưu.");
                var picked = await Eligible().Where(m => ids.Contains(m.IdMenuItem)).ToDictionaryAsync(m => m.IdMenuItem);
                if (picked.Count != ids.Length)
                    return Reject("Có món hoặc danh mục đã ngừng hoạt động. Vui lòng chọn lại.");

                // Free old unique keys before assigning swapped positions, within the same transaction.
                foreach (var item in current) item.ClearFeature();
                await _context.SaveChangesAsync();
                for (var i = 0; i < slots.Length; i++)
                {
                    if (slots[i] is not int id) continue;
                    picked[id].IsFeatured = true;
                    picked[id].FeaturedOrder = i + 1;
                }
                await _context.SaveChangesAsync();
                await tx.CommitAsync();
                TempData["Success"] = $"Đã lưu {ids.Length}/6 món nổi bật.";
                return RedirectToAction(nameof(Featured));
            }
            catch (Exception ex) when (ex is DbUpdateException or System.Data.Common.DbException)
            {
                _logger.LogWarning(ex, "Không thể lưu món nổi bật");
                return Reject("Không thể lưu. Vui lòng kiểm tra danh sách mới nhất và thử lại.");
            }
        }

        // GET: Thêm mới món ăn
        public IActionResult Create()
        {
            ViewBag.Categories = new SelectList(_context.tblMenuCategory.ToList(), "IdCategory", "Title");
            return View();
        }

        // POST: Thêm mới món ăn
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Create(tblMenuItem item, IFormFile imageFile)
        {
            if (!Request.Form.ContainsKey("IsActive"))
                item.IsActive = false;
            else
                item.IsActive = true;

            if (ModelState.IsValid)
            {
                item.PriceCost = item.PriceCost.HasValue ? Math.Max(0, item.PriceCost.Value) : null;
                if (imageFile != null && imageFile.Length > 0)
                {
                    var fileName = Path.GetFileName(imageFile.FileName);
                    var folderPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "assets", "img", "menu");
                    if (!Directory.Exists(folderPath))
                        Directory.CreateDirectory(folderPath);
                    var filePath = Path.Combine(folderPath, fileName);
                    using (var stream = new FileStream(filePath, FileMode.Create))
                    {
                        imageFile.CopyTo(stream);
                    }
                    item.Image = "/assets/img/menu/" + fileName;
                }
                item.Star = default; // Ignore client input for the legacy column on insert.
                item.CreatedDate = DateTime.Now;
                item.CreatedBy = User.Identity?.Name ?? "admin";

                _context.tblMenuItem.Add(item);
                _context.SaveChanges();
                TempData["Success"] = "Thêm món ăn thành công!";
                return RedirectToAction("Index");
            }
            ViewBag.Categories = new SelectList(_context.tblMenuCategory.ToList(), "IdCategory", "Title", item.IdCategory);
            return View(item);
        }

        // GET: Sửa món ăn
        public IActionResult Edit(int id)
        {
            var item = _context.tblMenuItem.Find(id);
            if (item == null)
                return NotFound();
            ViewBag.Categories = new SelectList(_context.tblMenuCategory.ToList(), "IdCategory", "Title", item.IdCategory);
            ViewBag.Rating = MenuRatingService.Load(_context, [id]).GetValueOrDefault(id);
            return View(item);
        }

        // POST: Sửa món ăn
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Edit(tblMenuItem item, IFormFile? imageFile, string? OldImage)
        {
            ModelState.Remove("imageFile");
            ModelState.Remove("OldImage");
            // The checkbox tag helper posts a hidden false value when unchecked.
            if (!Request.Form.ContainsKey("IsActive")) item.IsActive = false;

            if (!ModelState.IsValid)
            {
                // In lỗi ra console để debug nếu có
                foreach (var error in ModelState.Values.SelectMany(v => v.Errors))
                {
                    Console.WriteLine(error.ErrorMessage);
                }
                ViewBag.Categories = new SelectList(_context.tblMenuCategory.ToList(), "IdCategory", "Title", item.IdCategory);
                ViewBag.Rating = MenuRatingService.Load(_context, [item.IdMenuItem]).GetValueOrDefault(item.IdMenuItem);
                return View(item);
            }

            using var transaction = _context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
            var dbItem = _context.tblMenuItem.Find(item.IdMenuItem);
            if (dbItem == null)
                return NotFound();

            dbItem.Title = item.Title;
            dbItem.Alias = item.Alias;
            dbItem.Description = item.Description;
            dbItem.Price = item.Price;
            dbItem.PriceCost = item.PriceCost.HasValue ? Math.Max(0, item.PriceCost.Value) : null;
            dbItem.PriceSale = item.PriceSale;
            dbItem.IdCategory = item.IdCategory;
            dbItem.Quantity = item.Quantity;
            dbItem.Detail = item.Detail;
            dbItem.IsActive = item.IsActive;

            if (imageFile != null && imageFile.Length > 0)
            {
                var fileName = Path.GetFileName(imageFile.FileName);
                var folderPath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "assets", "img", "menu");
                if (!Directory.Exists(folderPath))
                    Directory.CreateDirectory(folderPath);
                var filePath = Path.Combine(folderPath, fileName);
                using (var stream = new FileStream(filePath, FileMode.Create))
                {
                    imageFile.CopyTo(stream);
                }
                dbItem.Image = "/assets/img/menu/" + fileName;
            }
            else
            {
                dbItem.Image = OldImage;
            }

            dbItem.ModifiedDate = DateTime.Now;
            dbItem.ModifiedBy = User.Identity?.Name ?? "admin";

            if (!dbItem.IsActive || !_context.tblMenuCategory.Any(c => c.IdCategory == item.IdCategory && c.IsActive))
                dbItem.ClearFeature();
            _context.SaveChanges();
            transaction.Commit();

            TempData["Success"] = "Sửa món ăn thành công!";
            return RedirectToAction("Index");
        }

        // Xoá món ăn
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Delete(int id)
        {
            var item = _context.tblMenuItem.Find(id);
            if (item != null)
            {
                _context.tblMenuItem.Remove(item);
                _context.SaveChanges();
            }
            return RedirectToAction("Index");
        }

        // Đổi trạng thái hoạt động
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult IsActive(int id, bool? isActive)
        {
            if (!ModelState.IsValid || !isActive.HasValue) return BadRequest();
            using var transaction = _context.Database.BeginTransaction(System.Data.IsolationLevel.Serializable);
            var item = _context.tblMenuItem.Find(id);
            if (item != null)
            {
                item.IsActive = isActive.Value;
                if (!item.IsActive) item.ClearFeature();
                _context.SaveChanges();
                transaction.Commit();
            }
            return RedirectToAction("Index");
        }

    }
}
