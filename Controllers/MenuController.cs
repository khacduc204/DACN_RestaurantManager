using System;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using KD_Restaurant.Models;
using KD_Restaurant.ViewModels;
using KD_Restaurant.Services;

namespace KD_Restaurant.Controllers
{
    public class MenuController : Controller
    {
        private readonly KDContext _context;

        public MenuController(KDContext context)
        {
            _context = context;
        }

        private sealed record CatalogKey(int Key, string? Name, int Price);

        public async Task<IActionResult> Index(int page = 1, int? categoryId = null, bool combosOnly = false, string? q = null, string? sort = null)
        {
            const int PageSize = 12;
            page = page < 1 ? 1 : page;

            var categories = await _context.tblMenuCategory
                .Where(c => c.IsActive)
                .ToListAsync();
            ViewBag.Categories = categories;
            if(combosOnly)categoryId=null;
            if(categoryId.HasValue&&!categories.Any(c=>c.IdCategory==categoryId))return NotFound();

            var query = _context.tblMenuItem
                .AsNoTracking()
                .Include(m => m.Category)
                .Where(m => m.IsActive);
            var comboQuery=new ComboCatalog(_context).ForDisplay();
            if(combosOnly)query=query.Where(m=>false);
            if(categoryId.HasValue){query=query.Where(m=>m.IdCategory==categoryId);comboQuery=comboQuery.Where(c=>false);}
            // Only lightweight sort keys span the catalog. Load full items and Combo components for this page.
            var dishes = await query.Select(m => new { Id=m.IdMenuItem, Name=m.Title, m.Price, m.PriceSale }).ToListAsync();
            var sets = await comboQuery.Select(c => new { Id=c.IdCombo, c.Name, c.Price }).ToListAsync();
            var products = dishes.Select(m => new CatalogKey(m.Id,m.Name, KD_Restaurant.Utilities.OrderMoney.CatalogPrice(m.Price,m.PriceSale)))
                .Concat(sets.Select(c => new CatalogKey(-c.Id,c.Name,c.Price)));
            q = q?.Trim();
            var comparer = System.Globalization.CultureInfo.GetCultureInfo("vi-VN").CompareInfo;
            if (!string.IsNullOrEmpty(q))
                products = products.Where(p => comparer.IndexOf((p.Key < 0 ? "Combo " : "") + p.Name, q,
                    System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0);
            var matches = products.ToArray();
            var totalItems = matches.Length;
            var totalPages = Math.Max(1, (int)Math.Ceiling(totalItems / (double)PageSize));
            page = Math.Min(page, totalPages);
            var scores = sort == "rating" ? await MenuRatingService.LoadAsync(_context, matches.Select(p => p.Key)) : null;
            var ordered = sort switch
            {
                "name" => matches.OrderBy(p => p.Name, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("vi-VN"), true)),
                "low" => matches.OrderBy(p => p.Price),
                "high" => matches.OrderByDescending(p => p.Price),
                "rating" => matches.OrderByDescending(p => scores!.ContainsKey(p.Key))
                    .ThenByDescending(p => scores!.GetValueOrDefault(p.Key).Score)
                    .ThenByDescending(p => scores!.GetValueOrDefault(p.Key).Count),
                _ => matches.OrderByDescending(p => p.Key < 0)
            };
            var keys = ordered.ThenByDescending(p => Math.Abs(p.Key)).ThenBy(p => p.Key)
                .Skip((page-1)*PageSize).Take(PageSize).Select(p => p.Key).ToArray();
            var menuIds = keys.Where(k => k > 0).ToArray();
            var comboIds = keys.Where(k => k < 0).Select(k => -k).ToArray();
            var menus=await query.Where(m=>menuIds.Contains(m.IdMenuItem)).ToDictionaryAsync(m=>m.IdMenuItem);
            var combos=await comboQuery.Where(c=>comboIds.Contains(c.IdCombo)).ToDictionaryAsync(c=>c.IdCombo);
            var items=keys.Select(k => k < 0 ? ComboCatalog.AsProduct(combos[-k]) : menus[k]).ToList();

            var viewModel = new MenuPageViewModel
            {
                Items = items,
                Ratings = scores ?? await MenuRatingService.LoadAsync(_context, menuIds),
                Search = q, Sort = sort,
                Combos=combos.Values.ToList(),SelectedCategoryId=categoryId,CombosOnly=combosOnly,
                CurrentPage = page,
                TotalPages = totalPages,
                PageSize = PageSize,
                TotalItems = totalItems
            };

            return View(viewModel);
        }

        [Route("/menu/{alias}-{id}.html")]
        public async Task<IActionResult> Details(int? id, int? stars = null, int page = 1)
        {
            if (id == null)
            {
                return NotFound();
            }

            var menuItem = await _context.tblMenuItem
                .Include(i => i.Category)
                .FirstOrDefaultAsync(m => m.IdMenuItem == id && m.IsActive);

            if (menuItem == null)
            {
                return NotFound();
            }

            var categories = await _context.tblMenuCategory
                .Where(c => c.IsActive)
                .ToListAsync();

            var relatedItems = await _context.tblMenuItem
                .Where(i => i.IdMenuItem != id && i.IdCategory == menuItem.IdCategory && i.IsActive)
                .OrderByDescending(i => i.IdMenuItem)
                .Take(5)
                .ToListAsync();

            var ratings = await MenuRatingService.LoadAsync(_context,
                relatedItems.Select(i => i.IdMenuItem).Append(menuItem.IdMenuItem));
            var summary = ratings.GetValueOrDefault(menuItem.IdMenuItem);
            const int pageSize = 5;
            if (stars is < 1 or > 5) stars = null;
            var count = stars is int filter ? summary.Votes(filter) : summary.Count;
            var pages = Math.Max(1, (int)Math.Ceiling(count / (double)pageSize));
            page = Math.Clamp(page, 1, pages);

            var query = MenuRatingService.PublicReviews(_context).Where(r => r.IdMenuItem == menuItem.IdMenuItem);
            if (stars.HasValue) query = query.Where(r => r.Rating == stars);
            var reviews = await query.OrderByDescending(r => r.CreatedDate).ThenByDescending(r => r.IdMenuReview)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(r => new MenuReviewViewModel
                {
                    Id = r.IdMenuReview, Name = r.Name, Detail = r.Detail,
                    Rating = r.Rating!.Value, CreatedDate = r.CreatedDate
                }).ToListAsync();

            return View(new MenuDetailViewModel
            {
                Item = menuItem, Categories = categories, RelatedItems = relatedItems,
                Ratings = ratings, Reviews = reviews, FilterStars = stars, Page = page, Pages = pages,
                RatingBreakdown = Enumerable.Range(1, 5).Reverse().Select(star => new RatingBucketViewModel
                {
                    Star = star, Count = summary.Votes(star),
                    Percentage = summary.Count == 0 ? 0 : 100d * summary.Votes(star) / summary.Count
                }).ToList()
            });
        }

        [HttpPost, ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateReview(int menuid, string? name, string? phone, int rating,
            string? message, [FromServices] KD_Restaurant.Localization.CustomerText text)
        {
            JsonResult Reject(string key) => Json(new { status = false, message = text["Dish." + key] });
            name = name?.Trim();
            phone = phone?.Trim();
            message = message?.Trim();
            if (menuid <= 0) return Reject("Unavailable");
            if (rating is < 1 or > 5) return Reject("InvalidRating");
            if (string.IsNullOrEmpty(name) || name.Length > 150 || !name.Any(char.IsLetter))
                return Reject("InvalidName");
            if (phone is not { Length: 10 } || !phone.All(char.IsAsciiDigit))
                return Reject("InvalidPhone");
            if (string.IsNullOrEmpty(message) || message.Length > 500) return Reject("InvalidDetail");
            if (!ModelState.IsValid) return Reject("Error");

            try
            {
                if (!await _context.tblMenuItem.AnyAsync(m => m.IdMenuItem == menuid && m.IsActive &&
                    m.Category != null && m.Category.IsActive)) return Reject("Unavailable");
                _context.tblMenuReview.Add(new tblMenuReview
                {
                    IdMenuItem = menuid, Name = name, Phone = phone, Rating = rating, Detail = message,
                    CreatedDate = DateTime.Now, CreatedBy = name, IsActive = false, Image = string.Empty
                });
                await _context.SaveChangesAsync();
                return Json(new { status = true, message = text["Dish.Sent"] });
            }
            catch (Exception ex) when (ex is DbUpdateException or System.Data.Common.DbException)
            {
                return Reject("Error");
            }
        }
    }
}
