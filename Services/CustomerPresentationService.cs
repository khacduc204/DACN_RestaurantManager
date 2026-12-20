using KD_Restaurant.Models;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;
using KD_Restaurant.Options;
using Microsoft.Extensions.Options;
namespace KD_Restaurant.Services;

// Scoped, read-only presentation adapter. Header, Home and footer share one load per request.
public sealed class CustomerPresentationService(KDContext db, IHttpContextAccessor? http = null, IOptions<HomeWeatherOptions>? weather = null)
{
    private Task<CustomerChromeViewModel>? chrome;
    public Task<CustomerChromeViewModel> ChromeAsync() => chrome ??= ReadAsync();
    private async Task<CustomerChromeViewModel> ReadAsync()
    {
        var branches = await db.tblBranch.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.IdBranch).ToListAsync();
        var session = http?.HttpContext?.Features.Get<Microsoft.AspNetCore.Http.Features.ISessionFeature>()?.Session;
        var requested = HomeBranchSelection.Preferred(session);
        var selected = branches.FirstOrDefault(b => b.IdBranch == requested) ?? branches.FirstOrDefault(b => b.IdBranch == weather?.Value.DefaultBranchId) ?? branches.FirstOrDefault();
        return new() { Restaurant = await db.tblRestaurantInfo.AsNoTracking().OrderBy(i => i.Id).FirstOrDefaultAsync(), Branches = branches, SelectedBranchId = selected?.IdBranch };
    }
    private async Task<List<tblMenuItem>> FeaturedAsync()
    {
        var eligible = db.tblMenuItem.AsNoTracking().Where(m => m.IsActive && m.Category != null && m.Category.IsActive);
        var chosen = await eligible.Include(m => m.Category).Where(m => m.IsFeatured)
            .OrderBy(m => m.FeaturedOrder).Take(6).ToListAsync();
        if (chosen.Count == 6) return chosen;

        // Fill from the least represented category, breaking ties by the newest available ID.
        var selected = chosen.Select(m => m.IdMenuItem).ToHashSet();
        var pool = await eligible.Where(m => !m.IsFeatured)
            .OrderByDescending(m => m.IdMenuItem).Select(m => new { m.IdMenuItem, m.IdCategory }).ToListAsync();
        var counts = chosen.GroupBy(m => m.IdCategory).ToDictionary(g => g.Key, g => g.Count());
        var extras = new List<int>();
        while (selected.Count < 6)
        {
            var next = pool.Where(m => !selected.Contains(m.IdMenuItem))
                .MinBy(m => counts.GetValueOrDefault(m.IdCategory));
            if (next == null) break;
            selected.Add(next.IdMenuItem);
            extras.Add(next.IdMenuItem);
            counts[next.IdCategory] = counts.GetValueOrDefault(next.IdCategory) + 1;
        }
        if (extras.Count > 0)
        {
            var rows = await eligible.Include(m => m.Category).Where(m => extras.Contains(m.IdMenuItem)).ToListAsync();
            chosen.AddRange(rows.OrderBy(m => extras.IndexOf(m.IdMenuItem)));
        }
        return chosen;
    }

    public async Task<HomePresentationViewModel> HomeAsync()
    {
        var now = DateTime.UtcNow;
        var chrome = await ChromeAsync();
        var featured = await FeaturedAsync();
        return new()
        {
            Chrome = chrome,
            Featured = featured,
            Ratings = await MenuRatingService.LoadAsync(db, featured.Select(m => m.IdMenuItem)),
            Combos = await new ComboCatalog(db).ForDisplay(chrome.SelectedBranchId).OrderByDescending(c => c.IdCombo).Take(3).ToListAsync(),
            // Public program information, not a personalized eligibility/remaining-quota promise.
            Promotions = await db.tblPromotion.AsNoTracking().Include(p => p.Branches).ThenInclude(b => b.Branch)
                .Where(p => p.IsActive && p.StartAtUtc <= now && p.EndAtUtc > now &&
                    (p.ApplyToAllBranches || p.Branches.Any(b => b.Branch.IsActive && b.IdBranch == chrome.SelectedBranchId)))
                .OrderBy(p => p.EndAtUtc).Take(3).ToListAsync()
        };
    }
}
