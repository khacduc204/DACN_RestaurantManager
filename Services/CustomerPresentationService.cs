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
    public async Task<HomePresentationViewModel> HomeAsync()
    {
        var now = DateTime.UtcNow;
        var chrome = await ChromeAsync();
        return new()
        {
            Chrome = chrome,
            Featured = await db.tblMenuItem.AsNoTracking().Include(m => m.Category)
                .Where(m => m.IsActive && m.Category != null && m.Category.IsActive)
                .OrderByDescending(m => m.IdMenuItem).Take(6).ToListAsync(),
            Combos = await new ComboCatalog(db).ForDisplay(chrome.SelectedBranchId).OrderByDescending(c => c.IdCombo).Take(3).ToListAsync(),
            // Public program information, not a personalized eligibility/remaining-quota promise.
            Promotions = await db.tblPromotion.AsNoTracking().Include(p => p.Branches).ThenInclude(b => b.Branch)
                .Where(p => p.IsActive && p.StartAtUtc <= now && p.EndAtUtc > now &&
                    (p.ApplyToAllBranches || p.Branches.Any(b => b.Branch.IsActive && b.IdBranch == chrome.SelectedBranchId)))
                .OrderBy(p => p.EndAtUtc).Take(3).ToListAsync()
        };
    }
}
