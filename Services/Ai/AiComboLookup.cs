using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Services.Ai;

// Lookup is independent of the menu suggestion limit, budget and serving scope.
// Only bounded matched records/components leave the backend; no client SQL/IDs.
public static class AiComboLookup
{
    private static string[] Words(string s)=>Regex.Matches(AiPrivacy.Normalize(s),@"[a-z0-9]+",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)).Select(m=>m.Value).Where(w=>w!="combo").ToArray();
    private static bool Near(string a,string b)
    {
        if(a==b)return true;if(a.Length<4||b.Length<4||Math.Abs(a.Length-b.Length)>1)return false;
        if(a.Length==b.Length)
        {
            var diff=Enumerable.Range(0,a.Length).Where(i=>a[i]!=b[i]).ToArray();
            return diff.Length==1||diff.Length==2&&diff[1]==diff[0]+1&&a[diff[0]]==b[diff[1]]&&a[diff[1]]==b[diff[0]];
        }
        var shorter=a.Length<b.Length?a:b;var longer=a.Length>b.Length?a:b;
        for(var i=0;i<longer.Length;i++)if(longer.Remove(i,1)==shorter)return true;return false;
    }
    public static double Score(string name,int price,string question)
    {
        var words=Words(name);if(words.Length==0)return 0;
        var query=Words(question);var normalized=string.Join(" ",query);var phrase=string.Join(" ",words);
        if(!AiPrivacy.Normalize(question).Contains("combo")&&words.All(w=>w is "giao" or "nha" or "hang" or "ca" or "hai"))return 0;
        if((" "+normalized+" ").Contains(" "+phrase+" ",StringComparison.Ordinal))return 2;
        var overlap=words.Distinct().Count(w=>query.Any(q=>Near(w,q)));
        var substantive=words.Any(w=>w.Length>=3&&query.Any(q=>Near(w,q))&&w is not("mua" or "dai" or "hang"));
        if(substantive&&words.Zip(words.Skip(1)).Any(pair=>normalized.Contains(pair.First+" "+pair.Second,StringComparison.Ordinal)))return 0.9;
        var ratio=(double)overlap/words.Distinct().Count();
        if(substantive&&ratio>=0.6)return ratio;
        // A price is a search hint, not an assertion that an item exists.
        var amount=new AiChatRequest{Text=question};AiPrivacy.ReadPreferences(amount);
        return AiPrivacy.Normalize(question).Contains("combo")&&amount.Budget==price?0.55:0;
    }
    public static async Task<List<AiProduct>> SearchAsync(KDContext db,string question,int? branch,OrderType? type,CancellationToken ct)
    {
        // No Take before name matching: a named Combo after 60 dishes/30 Combos
        // must still be found. Metadata stays on this server.
        var names=await db.Combos.AsNoTracking().Select(c=>new{c.IdCombo,c.Name,c.Price}).ToListAsync(ct);
        var ids=names.Select(c=>(c.IdCombo,Score:Score(c.Name,c.Price,question))).Where(c=>c.Score>0).OrderByDescending(c=>c.Score).ThenBy(c=>c.IdCombo).Take(3).Select(c=>c.IdCombo).ToArray();
        if(ids.Length==0)return [];
        var rows=await db.Combos.AsNoTracking().Include(c=>c.Items).ThenInclude(i=>i.MenuItem).ThenInclude(m=>m.Category)
            .Include(c=>c.Branches).ThenInclude(b=>b.Branch).Where(c=>ids.Contains(c.IdCombo)).ToListAsync(ct);
        var catalog=new ComboCatalog(db);
        var publicIds=await catalog.ForDisplay().Where(c=>ids.Contains(c.IdCombo)).Select(c=>c.IdCombo).ToArrayAsync(ct);
        var branchIds=await catalog.ForDisplay(branch).Where(c=>ids.Contains(c.IdCombo)).Select(c=>c.IdCombo).ToArrayAsync(ct);
        var allowed=await catalog.Available(branch,type).Where(c=>ids.Contains(c.IdCombo)).Select(c=>c.IdCombo).ToArrayAsync(ct);
        return ids.Select(id=>
        {
            var c=rows.Single(x=>x.IdCombo==id);
            string? reason=!c.IsActive?"Combo đã ngừng kinh doanh.":!publicIds.Contains(id)?"Combo chưa đủ thành phần hoạt động để đặt mua.":
                !branchIds.Contains(id)?"Combo không áp dụng tại chi nhánh đã chọn.":type.HasValue&&!ComboCatalog.Supports(c.OrderTypeScope,type.Value)?ComboCatalog.ScopeWarning(c):
                !allowed.Contains(id)?"Phạm vi Combo chưa hợp lệ.":null;
            return new AiProduct(-id,c.Name,c.Price,c.Image,true,ComboCatalog.ScopeLabel(c.OrderTypeScope),reason==null,"/Combo")
            {
                Components=c.Items.OrderBy(i=>i.IdMenuItem).Select(i=>new AiComboPart(i.IdMenuItem,i.MenuItem.Title??$"Món #{i.IdMenuItem}",i.Quantity)).ToArray(),
                Branches=c.Branches.OrderBy(b=>b.IdBranch).Select(b=>new AiComboBranch(b.IdBranch,b.Branch.BranchName??$"Chi nhánh #{b.IdBranch}")).ToArray(),
                AllBranches=c.ApplyToAllBranches,UnavailableReason=reason
            };
        }).ToList();
    }
    public static object Payload(AiProduct p)=>new{p.Key,p.Name,p.Price,p.Combo,p.Scope,p.Eligible,p.UnavailableReason,p.AllBranches,p.Branches,p.Components};
    public static string Describe(IReadOnlyList<AiProduct> matches)=>string.Join("\n",matches.Select(p=>
        $"**{p.Name}** · {p.Price.ToString("N0",System.Globalization.CultureInfo.GetCultureInfo("vi-VN"))}đ · {p.Scope}. Thành phần: {string.Join("; ",p.Components.Select(i=>$"{i.Name} × {i.Quantity}"))}. "+
        (p.AllBranches?"Áp dụng toàn chuỗi. ":"Chi nhánh: "+string.Join(", ",p.Branches.Select(b=>b.Name))+". ")+
        (p.Eligible?"Có thể chọn theo chi nhánh/hình thức hiện tại; backend sẽ kiểm tra lại trước xác nhận.":p.UnavailableReason)));
}
