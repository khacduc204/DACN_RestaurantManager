using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Models;

public partial class KDContext
{
    // Shared by Cart, counter, first/additional Order and staff add-item paths.
    // Existing lines (including historical NULLs) are never repriced or backfilled.
    private async Task CaptureNewCostSnapshotsAsync(bool async, CancellationToken ct = default)
    {
        ChangeTracker.DetectChanges();
        var entries = ChangeTracker.Entries<tblOrder_detail>().ToArray();
        if(ChangeTracker.Entries<tblOrderComboComponent>().Any(e=>e.State==EntityState.Modified))
            throw new InvalidOperationException("Không được sửa thành phần Combo đã snapshot.");
        if(ChangeTracker.Entries<tblOrderComboComponent>().Any(e=>
            e.State==EntityState.Deleted&&!entries.Any(d=>d.State==EntityState.Deleted&&d.Entity.Id==e.Entity.OrderDetailId)||
            e.State==EntityState.Added&&!entries.Any(d=>d.State==EntityState.Added&&ReferenceEquals(d.Entity,e.Entity.OrderDetail))))
            throw new InvalidOperationException("Thành phần chỉ được tạo/xóa cùng dòng Combo; không sửa lịch sử riêng.");
        foreach (var entry in entries.Where(e => e.State == EntityState.Modified))
            if (entry.Property(d => d.UnitCostSnapshot).IsModified || entry.Property(d => d.CostSnapshotAtUtc).IsModified ||
                entry.Property(d => d.IdCombo).IsModified || entry.Property(d => d.IdMenuItem).IsModified ||
                entry.Property(d => d.ComboNameSnapshot).IsModified)
                throw new InvalidOperationException("Không được sửa snapshot giá vốn của dòng món đã lưu.");
        var added = entries.Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToArray();
        if (added.Length == 0) return;
        var ids = added.Where(d => d.IdMenuItem.HasValue).Select(d => d.IdMenuItem!.Value).Distinct().ToArray();
        var query = tblMenuItem.AsNoTracking().Where(m => ids.Contains(m.IdMenuItem))
            .Select(m => new { m.IdMenuItem, Cost = (int?)m.PriceCost });
        var costs = async ? await query.ToDictionaryAsync(m => m.IdMenuItem, m => m.Cost, ct)
            : query.ToDictionary(m => m.IdMenuItem, m => m.Cost);
        var now = DateTime.UtcNow;
        foreach (var line in added)
        {
            if(line.IdCombo is int comboId)
            {
                if(line.IdMenuItem.HasValue)throw new InvalidOperationException("Một dòng chỉ được có món lẻ hoặc Combo.");
                if(Database.CurrentTransaction==null)throw new InvalidOperationException("Snapshot Combo cần transaction của Order.");
                var comboQuery=Combos.Include(c=>c.Items).ThenInclude(i=>i.MenuItem).ThenInclude(m=>m.Category).Include(c=>c.Branches);
                var combo=async?await comboQuery.SingleAsync(c=>c.IdCombo==comboId,ct):comboQuery.Single(c=>c.IdCombo==comboId);
                var order=line.Order??(async?await tblOrder.Include(o=>o.Booking).SingleAsync(o=>o.IdOrder==line.IdOrder,ct):tblOrder.Include(o=>o.Booking).Single(o=>o.IdOrder==line.IdOrder));
                var branchId=KD_Restaurant.Services.OrderBusinessContext.Resolve(order).BranchId;
                KD_Restaurant.Services.ComboCatalog.RequireScope(combo,order.OrderType);
                if(!combo.IsActive||combo.Items.Count==0||combo.Items.Any(i=>!i.MenuItem.IsActive||i.MenuItem.Category?.IsActive!=true||i.Quantity<=0)||
                    (!combo.ApplyToAllBranches&&!combo.Branches.Any(b=>b.IdBranch==branchId))||line.PriceSale!=combo.Price||line.OriginalPrice!=combo.Price)
                    throw new InvalidOperationException("Combo đã thay đổi hoặc không còn khả dụng. Tải lại đơn trước khi thêm.");
                if(line.ComboComponents.Count>0)throw new InvalidOperationException("Không nhận snapshot thành phần từ client.");
                line.ComboNameSnapshot=combo.Name;
                foreach(var component in combo.Items)
                    line.ComboComponents.Add(new(){IdMenuItem=component.IdMenuItem,MenuItemNameSnapshot=component.MenuItem.Title??$"Món #{component.IdMenuItem}",
                        QuantityPerCombo=component.Quantity,UnitCostSnapshot=component.MenuItem.PriceCost is >=0?component.MenuItem.PriceCost:null});
                line.UnitCostSnapshot=line.ComboComponents.All(c=>c.UnitCostSnapshot.HasValue)
                    ?line.ComboComponents.Sum(c=>c.UnitCostSnapshot!.Value*c.QuantityPerCombo):null;
                if(line.UnitCostSnapshot>9999999999m)throw new InvalidOperationException("Giá vốn Combo vượt giới hạn snapshot.");
                line.CostSnapshotAtUtc=line.UnitCostSnapshot.HasValue?now:null;
                continue;
            }
            var cost = line.IdMenuItem.HasValue && !line.IdCombo.HasValue ? costs.GetValueOrDefault(line.IdMenuItem.Value) : null;
            // Never trust a cost/timestamp attached to a request or unsupported Combo.
            line.UnitCostSnapshot = cost is >= 0 ? cost.Value : null;
            line.CostSnapshotAtUtc = line.UnitCostSnapshot.HasValue ? now : null;
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ProtectLedgerAsync().GetAwaiter().GetResult();
        CaptureNewCostSnapshotsAsync(false).GetAwaiter().GetResult();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await ProtectLedgerAsync();
        await CaptureNewCostSnapshotsAsync(true, cancellationToken);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }
}
