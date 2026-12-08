using System.ComponentModel.DataAnnotations;
using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public sealed class PromotionCatalogService(KDContext db, MomoSettlementService? settlement = null)
{
    public static DateTime ToUtc(DateTime local) => new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeSpan.FromHours(7)).UtcDateTime;
    public static DateTime ToLocal(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).AddHours(7);
    public static string Status(tblPromotion p, DateTime now) => !p.IsActive ? "Ngừng hoạt động" : now < p.StartAtUtc ? "Chưa bắt đầu" : now >= p.EndAtUtc ? "Hết hạn" : "Đang hoạt động";

    public async Task<int> SaveAsync(PromotionFormModel form)
    {
        await PromotionSchema.RequireAsync(db);
        Validator.ValidateObject(form, new ValidationContext(form), validateAllProperties: true);
        var code = form.Code.Trim().ToUpperInvariant();
        await using var tx = await PaymentTransaction.BeginAsync(db);
        if (form.Id > 0 && db.Database.IsSqlServer())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT [IdPromotion] FROM [dbo].[tblPromotion] WITH (UPDLOCK, HOLDLOCK) WHERE [IdPromotion] = {form.Id}");
        var entity = form.Id == 0 ? new tblPromotion() : await db.tblPromotion.Include(p => p.Branches).SingleOrDefaultAsync(p => p.IdPromotion == form.Id)
            ?? throw new OrderValueException("Không tìm thấy khuyến mãi.");
        if (await db.tblPromotion.AnyAsync(p => p.Code == code && p.IdPromotion != form.Id))
            throw new OrderValueException("Mã khuyến mãi đã tồn tại.");
        if (form.Id != 0)
        {
            if (form.MaxTotalUses is int total && (entity.MaxTotalUses == null || total < entity.MaxTotalUses))
            {
                if (settlement == null) throw new OrderValueException("Cần bằng chứng thanh toán khi thay đổi tổng hạn mức chương trình.");
                await new PromotionUsageService(db, settlement).AssertTotalCanChangeAsync(form.Id, total);
            }
            if (form.MaxUsesPerCustomer is int limit &&
                (entity.MaxUsesPerCustomer == null || limit < entity.MaxUsesPerCustomer))
            {
                if (settlement == null)
                    throw new OrderValueException("Cần bộ kiểm tra bằng chứng thanh toán để thay đổi giới hạn của chương trình hiện hữu.");
                await new PromotionUsageService(db, settlement).AssertLimitCanChangeAsync(form.Id, limit);
            }
            if (entity.Code != code && (await db.tblOrderPromotion.AnyAsync(p => p.IdPromotion == form.Id) ||
                await db.Set<tblPromotionUsage>().AnyAsync(u => u.IdPromotion == form.Id)))
                throw new OrderValueException("Mã đã được sử dụng không được đổi. Hãy tạo chương trình mới.");
            SetVersion(entity, form.RowVersion);
        }
        var branchIds = form.ApplyToAllBranches ? new List<int>() : form.BranchIds.Distinct().ToList();
        if (await db.tblBranch.CountAsync(b => branchIds.Contains(b.IdBranch) && b.IsActive) != branchIds.Count)
            throw new OrderValueException("Danh sách có chi nhánh không tồn tại hoặc đã ngừng hoạt động.");
        entity.Code = code; entity.Name = form.Name.Trim(); entity.Description = form.Description?.Trim();
        entity.ProductScope=form.ProductScope;
        entity.OrderTypeScope=form.OrderTypeScope;
        entity.DiscountType = form.DiscountType; entity.PercentValue = form.PercentValue; entity.FixedAmount = form.FixedAmount;
        entity.MinOrderAmount = form.MinOrderAmount; entity.MaxDiscountAmount = form.MaxDiscountAmount;
        entity.MaxUsesPerCustomer = form.MaxUsesPerCustomer;
        entity.MaxTotalUses = form.MaxTotalUses;
        entity.StartAtUtc = ToUtc(form.StartLocal); entity.EndAtUtc = ToUtc(form.EndLocal);
        entity.ApplyToAllBranches = form.ApplyToAllBranches; entity.IsActive = form.IsActive;
        if (form.Id == 0) { entity.CreatedAtUtc = DateTime.UtcNow; db.tblPromotion.Add(entity); }
        else entity.UpdatedAtUtc = DateTime.UtcNow;
        foreach (var old in entity.Branches.Where(b => !branchIds.Contains(b.IdBranch)).ToList()) db.tblPromotionBranch.Remove(old);
        foreach (var id in branchIds.Where(id => !entity.Branches.Any(b => b.IdBranch == id)))
            entity.Branches.Add(new tblPromotionBranch { IdBranch = id });
        // Catalog edits never modify OrderPromotion snapshots, including unpaid confirmed requests.
        await db.SaveChangesAsync(); await tx.CommitAsync(); return entity.IdPromotion;
    }

    public async Task SetActiveAsync(int id, bool active, string? version)
    {
        await PromotionSchema.RequireAsync(db);
        var p = await db.tblPromotion.SingleOrDefaultAsync(p => p.IdPromotion == id) ?? throw new OrderValueException("Không tìm thấy khuyến mãi.");
        SetVersion(p, version); p.IsActive = active; p.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    public async Task DeleteUnusedAsync(int id, string? version)
    {
        await PromotionSchema.RequireAsync(db);
        await using var tx = await PaymentTransaction.BeginAsync(db);
        var p = await db.tblPromotion.Include(p => p.Branches).SingleOrDefaultAsync(p => p.IdPromotion == id)
            ?? throw new OrderValueException("Không tìm thấy khuyến mãi.");
        if (await db.tblOrderPromotion.AnyAsync(o => o.IdPromotion == id) || await db.Set<tblPromotionUsage>().AnyAsync(u => u.IdPromotion == id))
            throw new OrderValueException("Chương trình đã được sử dụng. Chỉ được ngừng kích hoạt.");
        SetVersion(p, version); db.tblPromotionBranch.RemoveRange(p.Branches); db.tblPromotion.Remove(p);
        await db.SaveChangesAsync(); await tx.CommitAsync();
    }

    private void SetVersion(tblPromotion p, string? value)
    {
        byte[] version;
        try { version = Convert.FromBase64String(value ?? ""); }
        catch (FormatException) { throw new OrderValueException("Phiên bản dữ liệu không hợp lệ. Vui lòng tải lại."); }
        if (version.Length != 8) throw new OrderValueException("Thiếu phiên bản dữ liệu. Vui lòng tải lại.");
        db.Entry(p).Property(p => p.RowVersion).OriginalValue = version;
    }

    public async Task<List<PromotionOffer>> OffersAsync(int branchId, int subtotal, int comboSubtotal = 0,OrderType orderType=OrderType.DineIn)
    {
        await PromotionSchema.RequireAsync(db);
        if(!Enum.IsDefined(orderType))throw new OrderValueException("Loại đơn không hợp lệ.");
        if (subtotal <= 0 || !await db.tblBranch.AnyAsync(b => b.IdBranch == branchId && b.IsActive)) return new();
        var now = DateTime.UtcNow;
        var programs = await db.tblPromotion.AsNoTracking().Include(p => p.Branches)
            .Where(p => (p.OrderTypeScope==3||p.OrderTypeScope==(byte)orderType)&&p.IsActive && p.StartAtUtc <= now && p.EndAtUtc > now && p.MinOrderAmount <= subtotal &&
                (p.ApplyToAllBranches || p.Branches.Any(b => b.IdBranch == branchId))).OrderBy(p => p.Code).ToListAsync();
        var result = new List<PromotionOffer>();
        foreach (var p in programs)
        {
            if (p.MaxTotalUses.HasValue)
            {
                if (settlement == null) throw new PromotionSchemaUnavailableException();
                var summary = await new PromotionUsageService(db, settlement).SummaryAsync(p.IdPromotion);
                if (summary.Remaining == 0) continue;
            }
            try
            {
                if (p.ApplyToAllBranches && p.Branches.Count != 0) continue;
                var discount = PromotionMoney.Discount(p.ProductScope==3?subtotal:p.ProductScope==2?comboSubtotal:subtotal-comboSubtotal, p.DiscountType, p.PercentValue, p.FixedAmount, p.MinOrderAmount, p.MaxDiscountAmount, subtotal);
                result.Add(new(p.Code, p.Name, discount, p.MinOrderAmount, p.EndAtUtc));
            }
            catch (OrderValueException) { /* Invalid/ineligible catalog rows are never offered. */ }
        }
        return result;
    }

    public async Task<PromotionOffer> QuoteAsync(int branchId, int subtotal, string code, int comboSubtotal = 0,OrderType orderType=OrderType.DineIn)
    {
        await PromotionSchema.RequireAsync(db);
        if(!Enum.IsDefined(orderType))throw new OrderValueException("Loại đơn không hợp lệ.");
        var normalized = code.Trim().ToUpperInvariant();
        var branch = await db.tblBranch.AsNoTracking().SingleOrDefaultAsync(b => b.IdBranch == branchId && b.IsActive)
            ?? throw new OrderValueException("Vui lòng chọn chi nhánh đang hoạt động.");
        var p = await db.tblPromotion.AsNoTracking().Include(p => p.Branches).SingleOrDefaultAsync(p => p.Code == normalized)
            ?? throw new OrderValueException("Mã khuyến mãi không tồn tại.");
        // Eligibility context only; no Booking or Order is inserted when previewing a cart.
        var context = new tblOrder { TotalAmount = subtotal, OrderType=orderType };
        if(orderType==OrderType.DineIn)context.Booking=new tblBooking{IdBranch=branchId,Branch=branch};
        else context.Delivery=new tblOrderDelivery{IdBranch=branchId,Branch=branch};
        OrderPromotionService.AssertEligibleProgram(p, context, DateTime.UtcNow);
        var discount = PromotionMoney.Discount(p.ProductScope==3?subtotal:p.ProductScope==2?comboSubtotal:subtotal-comboSubtotal, p.DiscountType, p.PercentValue, p.FixedAmount, p.MinOrderAmount, p.MaxDiscountAmount, subtotal);
        return new(p.Code, p.Name, discount, p.MinOrderAmount, p.EndAtUtc);
    }
}
