using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public sealed class UserBranchService(KDContext db, AccessControl access)
{
    public static string Version(IEnumerable<tblUserBranch> rows) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join(";", rows.OrderBy(a => a.IdBranch).Select(a => $"{a.IdBranch}|{a.IsActive}|{a.AssignedAtUtc.Ticks}")))));

    public async Task SaveAsync(ClaimsPrincipal caller, int targetId, IReadOnlyList<int> branchIds,
        bool confirmed, bool revokeAllConfirmed, string expectedVersion)
    {
        if (!await access.RouteAsync(caller, "UserBranch", "Edit")) throw new UnauthorizedAccessException();
        if (!confirmed || branchIds.Any(id => id <= 0) || branchIds.Distinct().Count() != branchIds.Count)
            throw new OrderValueException("Xác nhận thay đổi và chọn các chi nhánh hợp lệ, không trùng.");
        if (branchIds.Count == 0 && !revokeAllConfirmed) throw new OrderValueException("Cần xác nhận riêng việc thu hồi toàn bộ chi nhánh.");
        // A caller-owned transaction remains caller-owned (e.g. an account workflow or rollback-only verification).
        await using var tx = db.Database.CurrentTransaction == null ? await PaymentTransaction.BeginAsync(db) : null;
        if (db.Database.IsSqlServer())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT [IdUser] FROM [tblUser] WITH (UPDLOCK, HOLDLOCK) WHERE [IdUser] = {targetId}");
        var target = await db.tblUser.AsNoTracking().Where(u => u.IdUser == targetId && u.Role != null)
            .Select(u => new tblUser { IdUser=u.IdUser,IsActive=u.IsActive,IdRole=u.IdRole,Role=new tblRole { RoleName=u.Role!.RoleName } }).SingleOrDefaultAsync();
        var actor = await access.CurrentAsync(caller);
        if (target == null || actor == null || !RoleNames.IsEmployee(target.Role?.RoleName) || target.IdUser == actor.IdUser || access.IsSuperAdmin(target))
            throw new UnauthorizedAccessException();
        if (!target.IsActive && branchIds.Count > 0) throw new OrderValueException("Không cấp chi nhánh cho tài khoản đã khóa.");
        var rows = await db.tblUserBranch.Where(a => a.IdUser == targetId).ToListAsync();
        if (Version(rows) != expectedVersion) throw new OrderValueException("Phân công vừa thay đổi. Tải lại trang trước khi lưu.");
        var scope = await access.BranchesAsync(caller);
        if (!access.IsSuperAdmin(actor) && (target.Role!.RoleName == RoleNames.Admin ||
            rows.Any(a => a.IsActive && !scope.Any(b => b.IdBranch == a.IdBranch)))) throw new UnauthorizedAccessException();
        var validIds = await scope.Where(b => b.IsActive && branchIds.Contains(b.IdBranch)).Select(b => b.IdBranch).ToListAsync();
        if (validIds.Count != branchIds.Count) throw new OrderValueException("Chi nhánh không tồn tại, ngừng hoạt động hoặc ngoài phạm vi được cấp.");
        foreach (var row in rows)
        {
            var shouldBeActive = branchIds.Contains(row.IdBranch);
            if (shouldBeActive && !row.IsActive) row.AssignedAtUtc = DateTime.UtcNow;
            row.IsActive = shouldBeActive;
        }
        foreach (var id in branchIds.Where(id => rows.All(a => a.IdBranch != id)))
            db.tblUserBranch.Add(new tblUserBranch { IdUser=targetId, IdBranch=id });
        await db.SaveChangesAsync();
        var actual = await db.tblUserBranch.Where(a => a.IdUser == targetId && a.IsActive).Select(a => a.IdBranch).OrderBy(id => id).ToListAsync();
        if (!actual.SequenceEqual(branchIds.OrderBy(id => id))) throw new OrderValueException("Hậu kiểm phân công không khớp; không lưu thay đổi.");
        if (tx != null) await tx.CommitAsync();
        // Scopes are read from the database on every request; the cookie contains no assignment grants.
    }
}
