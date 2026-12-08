using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

// Backend operations only. The calling MVC action must authorize access to this exact Order/branch.
// Do not call these methods while another write transaction is open.
public sealed class OrderPromotionService(KDContext db, MomoSettlementService settlement)
{
    public async Task ApplyAsync(int orderId, string code, CancellationToken cancellationToken = default)
    {
        await PromotionSchema.RequireAsync(db);
        var normalized = code?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(normalized) || normalized.Length > 50)
            throw new OrderValueException("Mã khuyến mãi không hợp lệ.");
        await using var tx = await PaymentTransaction.BeginAsync(db);
        var order = await LoadEditableAsync(orderId, cancellationToken);
        await new PromotionUsageService(db, settlement).ReleaseAsync(orderId);
        await StageSnapshotAsync(db, order, normalized, cancellationToken);
        await new PromotionUsageService(db, settlement).CheckAvailableAsync(order.Promotion!.IdPromotion, order.IdCustomer!.Value, orderId);
        OrderMoney.AssertInvariant(order, order.tblOrder_detail, settlement.RedeemUnitVnd);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    // Also used by PlaceOrder inside its transaction, before the new Order is committed.
    internal static async Task StageSnapshotAsync(KDContext db, tblOrder order, string code, CancellationToken cancellationToken = default)
    {
        await PromotionSchema.RequireAsync(db);
        if (db.Database.CurrentTransaction == null || order.PaymentTime.HasValue || order.HasVoidMarker)
            throw new OrderValueException("Không thể áp dụng khuyến mãi ngoài giao dịch đơn mở.");
        var normalized = code.Trim().ToUpperInvariant();
        await PromotionCustomerIdentity.RequireOrderAsync(db, order);
        var now = DateTime.UtcNow;
        var program = await db.tblPromotion.Include(p => p.Branches)
            .SingleOrDefaultAsync(p => p.Code == normalized, cancellationToken)
            ?? throw new OrderValueException("Không tìm thấy chương trình khuyến mãi.");
        AssertEligibleProgram(program, order, now);
        var discount = PromotionMoney.Discount(PromotionMoney.Eligible(order,program.ProductScope), program.DiscountType,
            program.PercentValue, program.FixedAmount, program.MinOrderAmount, program.MaxDiscountAmount, order.TotalAmount);
        var snapshot = order.Promotion;
        if (snapshot == null)
        {
            snapshot = new tblOrderPromotion { IdOrder = order.IdOrder, Order = order };
            db.tblOrderPromotion.Add(snapshot);
            order.Promotion = snapshot;
        }
        Populate(snapshot, program, order, discount, now);
        // This is a preview only: no card balance/history is changed here.
        order.PointsRedeemed = 0;
        order.RedeemAmount = 0;
    }

    public async Task RemoveAsync(int orderId, CancellationToken cancellationToken = default)
    {
        await PromotionSchema.RequireAsync(db);
        await using var tx = await PaymentTransaction.BeginAsync(db);
        var order = await LoadEditableAsync(orderId, cancellationToken);
        await new PromotionUsageService(db, settlement).ReleaseAsync(orderId);
        if (order.Promotion is { } snapshot)
        {
            db.tblOrderPromotion.Remove(snapshot);
            order.Promotion = null;
        }
        order.PointsRedeemed = 0;
        order.RedeemAmount = 0;
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    private async Task<tblOrder> LoadEditableAsync(int orderId, CancellationToken token)
    {
        await PaymentTransaction.LockOrderAsync(db, orderId);
        var order = await db.tblOrder.Include(o => o.Booking).ThenInclude(b => b.Branch)
            .Include(o => o.tblOrder_detail).SingleOrDefaultAsync(o => o.IdOrder == orderId, token)
            ?? throw new OrderValueException("Không tìm thấy đơn hàng.");
        // Refresh tracked entities after taking the SQL lock, including an existing promotion snapshot.
        await db.Entry(order).ReloadAsync(token);
        if (order.Promotion != null) await db.Entry(order.Promotion).ReloadAsync(token);
        if (order.Booking == null || MomoSettlementService.IsClosed(order) ||
            order.Booking.PrePayment.GetValueOrDefault() != 0)
            throw new OrderValueException("Đơn hoặc đặt bàn không còn cho phép sửa khuyến mãi.");
        var evidence = (await BookingFinancialEvidence.ReadAsync(db, settlement, order.Booking, [order]))[orderId];
        RequireEditable(order, evidence);
        if (order.Booking.Branch is not { IsActive: true })
            throw new OrderValueException("Chi nhánh không hoạt động.");
        return order;
    }

    public static void RequireEditable(tblOrder order, OrderFinancialEvidence evidence)
    {
        if (order.PaymentTime.HasValue || order.HasVoidMarker || !evidence.HasItems ||
            !BookingOrderGuards.CanEditOrder(BookingOrderGuards.GetBookingLifecycle(order.Booking), evidence))
            throw new OrderValueException("Chỉ được sửa khuyến mãi trên đơn mở, chưa thanh toán và không có giao dịch cần xử lý.");
    }

    public static void AssertEligibleProgram(tblPromotion program, tblOrder order, DateTime now)
    {
        var branchId = OrderBusinessContext.Resolve(order).BranchId;
        if(program.OrderTypeScope is <1 or >3 || program.OrderTypeScope!=3&&program.OrderTypeScope!=(byte)order.OrderType)
            throw new OrderValueException("Mã không áp dụng cho hình thức nhận món đã chọn.");
        if (!program.IsActive) throw new OrderValueException("Chương trình đã ngừng hoạt động.");
        if (now < program.StartAtUtc) throw new OrderValueException("Chương trình chưa bắt đầu.");
        if (now >= program.EndAtUtc) throw new OrderValueException("Chương trình đã hết hạn.");
        if (!program.ApplyToAllBranches && !program.Branches.Any(b => b.IdBranch == branchId))
            throw new OrderValueException("Mã không áp dụng tại chi nhánh đã chọn.");
        if (!program.IsActive || program.StartAtUtc >= program.EndAtUtc ||
            now < program.StartAtUtc || now >= program.EndAtUtc || branchId <= 0 ||
            OrderBusinessContext.Branch(order) is not { IsActive: true } ||
            string.IsNullOrWhiteSpace(program.Code) || string.IsNullOrWhiteSpace(program.Name) ||
            (program.ApplyToAllBranches ? program.Branches.Count != 0 :
                !program.Branches.Any(b => b.IdBranch == branchId)))
            throw new OrderValueException("Khuyến mãi không còn hiệu lực hoặc không áp dụng cho chi nhánh này.");
    }

    public async Task<OrderPromotionPickerViewModel> PickerAsync(tblOrder order, bool isAdmin = false)
    {
        var schema = await PromotionSchema.ReadAsync(db);
        var evidence = order.Booking == null ? null : (await BookingFinancialEvidence.ReadAsync(db, settlement, order.Booking, [order]))[order.IdOrder];
        var canEdit = evidence != null && evidence.HasItems && !MomoSettlementService.IsClosed(order) && !order.PaymentTime.HasValue &&
            order.Booking!.PrePayment.GetValueOrDefault() == 0 && BookingOrderGuards.CanEditOrder(BookingOrderGuards.GetBookingLifecycle(order.Booking), evidence);
        return new OrderPromotionPickerViewModel { OrderId = order.IdOrder, BookingId = order.IdBooking, IsAdmin = isAdmin,
            IsDraft = false, DraftRequestKey = null,
            SchemaReady = schema.Ready, SchemaMessage = schema.Ready ? null : PromotionSchema.UnavailableMessage,
            CanEdit = canEdit && schema.Ready, AppliedCode = order.Promotion?.PromotionCodeSnapshot, AppliedName = order.Promotion?.PromotionNameSnapshot,
            ExpiresAtUtc = order.Promotion?.QuoteExpiresAtUtc, IsExpired = canEdit && order.Promotion?.QuoteExpiresAtUtc <= DateTime.UtcNow,
            Offers = canEdit && schema.Ready ? await new PromotionCatalogService(db, settlement).OffersAsync(order.Booking!.IdBranch ?? 0, order.TotalAmount ?? 0, ComboSubtotal(order)) : new() };
    }

    private static int ComboSubtotal(tblOrder order) => OrderMoney.Sum(order.tblOrder_detail.Where(d=>d.IdCombo.HasValue).Select(d=>d.Amount));

    private static void Populate(tblOrderPromotion p, tblPromotion program, tblOrder order, int discount, DateTime now)
    {
        p.IdPromotion = program.IdPromotion;
        p.IdBranchSnapshot = OrderBusinessContext.Resolve(order).BranchId;
        p.PromotionCodeSnapshot = program.Code;
        p.PromotionNameSnapshot = program.Name;
        p.DiscountTypeSnapshot = program.DiscountType;
        p.PercentValueSnapshot = program.PercentValue;
        p.FixedAmountSnapshot = program.FixedAmount;
        p.MinOrderAmountSnapshot = program.MinOrderAmount;
        p.MaxDiscountAmountSnapshot = program.MaxDiscountAmount;
        p.ProductScopeSnapshot = program.ProductScope;
        p.OrderTypeScopeSnapshot = program.OrderTypeScope;
        p.EligibleAmount = PromotionMoney.Eligible(order,program.ProductScope);
        p.DiscountAmount = discount;
        p.AppliedAtUtc = now;
        p.QuoteExpiresAtUtc = new[] { now.AddMinutes(30), program.EndAtUtc }.Min();
        p.ConfirmedAtUtc = null;
    }

    // Called only inside the existing item-edit transaction after its readiness guard and Order lock.
    internal static async Task RequoteAfterItemsAsync(KDContext db, tblOrder order, int redeemUnit)
    {
        if (db.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Repricing requires the item-edit transaction.");
        if (order.Promotion is not { } p) return;
        var lines=await db.tblOrder_detail.Where(d=>d.IdOrder==order.IdOrder).ToListAsync();
        foreach(var entry in db.ChangeTracker.Entries<tblOrder_detail>().Where(e=>e.Entity.IdOrder==order.IdOrder&&e.State!=EntityState.Unchanged).ToArray())
        { lines.RemoveAll(d=>ReferenceEquals(d,entry.Entity)||d.Id!=0&&d.Id==entry.Entity.Id);if(entry.State!=EntityState.Deleted)lines.Add(entry.Entity); }
        order.tblOrder_detail=lines;
        await PromotionSchema.RequireAsync(db);
        var program = await db.tblPromotion.Include(c => c.Branches)
            .SingleOrDefaultAsync(c => c.IdPromotion == p.IdPromotion);
        var now = DateTime.UtcNow;
        try
        {
            if (program == null) throw new OrderValueException("Chương trình không còn tồn tại.");
            AssertEligibleProgram(program, order, now);
            var discount = PromotionMoney.Discount(PromotionMoney.Eligible(order,program.ProductScope), program.DiscountType,
                program.PercentValue, program.FixedAmount, program.MinOrderAmount, program.MaxDiscountAmount, order.TotalAmount);
            Populate(p, program, order, discount, now);
        }
        catch (OrderValueException)
        {
            // Invalidated quotes must be shown as removed; never retain an ineligible discount.
            db.tblOrderPromotion.Remove(p);
            order.Promotion = null;
        }
        order.PointsRedeemed = Math.Min(order.PointsRedeemed.GetValueOrDefault(), order.AmountAfterPromotion / redeemUnit);
        order.RedeemAmount = OrderMoney.Product(order.PointsRedeemed.Value, redeemUnit);
        OrderMoney.AssertRedemption(order, order.TotalAmount!.Value, redeemUnit);
    }
}
