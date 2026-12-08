using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public sealed class PromotionUsageService(KDContext db, MomoSettlementService settlement)
{
    public const string LimitMessage = "Bạn đã sử dụng hết số lần cho phép của mã khuyến mãi này.";

    // Previews are advisory; ReserveAsync repeats this under a SQL lock.
    public async Task CheckAvailableAsync(int promotionId, int customerId, int? excludingOrder = null)
    {
        await PromotionSchema.RequireAsync(db);
        var program = await db.tblPromotion.AsNoTracking().SingleAsync(p => p.IdPromotion == promotionId);
        if (program.MaxTotalUses is int total && await OccupiedAsync(promotionId, null, excludingOrder) >= total)
            throw new OrderValueException("Chương trình đã hết tổng lượt khả dụng (bao gồm lượt đang giữ).");
        if (program.MaxUsesPerCustomer is not int limit) return;
        if (await OccupiedAsync(promotionId, customerId, excludingOrder) >= limit)
            throw new OrderValueException(LimitMessage);
    }

    public async Task AssertLimitCanChangeAsync(int promotionId, int limit)
    {
        await PromotionSchema.RequireAsync(db);
        var customers = await db.Set<tblPromotionUsage>().Where(u => u.IdPromotion == promotionId).Select(u => u.IdCustomer)
            .Union(db.tblOrder.Where(o => o.Promotion != null && o.Promotion.IdPromotion == promotionId && o.IdCustomer != null)
                .Select(o => o.IdCustomer!.Value)).Distinct().ToListAsync();
        // Also verify unattributed legacy data; it must not silently disappear from the check.
        foreach (var customer in customers.Append(0))
            if (await OccupiedAsync(promotionId, customer, null) > limit)
                throw new OrderValueException("Không thể giảm giới hạn thấp hơn lượt đã dùng và đang giữ. Lịch sử và lượt giữ hiện có được bảo toàn.");
    }
    public async Task AssertTotalCanChangeAsync(int promotionId, int limit)
    {
        await PromotionSchema.RequireAsync(db);
        if (await OccupiedAsync(promotionId, null, null) > limit)
            throw new OrderValueException("Không thể giảm tổng hạn mức thấp hơn lượt đã dùng và đang giữ.");
    }
    public async Task<(int Redeemed, int Reserved, int Released, int Occupied, int? Remaining)> SummaryAsync(int promotionId)
    {
        await PromotionSchema.RequireAsync(db);
        var program = await db.tblPromotion.AsNoTracking().SingleAsync(p=>p.IdPromotion==promotionId);
        var used = await db.tblPromotionUsage.CountAsync(p=>p.IdPromotion==promotionId && p.State==PromotionUsageState.Redeemed);
        var held = await db.tblPromotionUsage.CountAsync(p=>p.IdPromotion==promotionId && p.State==PromotionUsageState.Reserved);
        var released = await db.tblPromotionUsage.CountAsync(p=>p.IdPromotion==promotionId && p.State==PromotionUsageState.Released);
        var occupied = await OccupiedAsync(promotionId, null, null);
        return (used,held,released,occupied,program.MaxTotalUses.HasValue?Math.Max(0,program.MaxTotalUses.Value-occupied):null);
    }

    private async Task LockAsync(int promotionId)
    {
        if (db.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Promotion usage requires the caller's payment transaction and Order lock.");
        // All reservations and catalog changes take this same row lock. It exists even for
        // a first-time customer with no usage rows, so an empty range cannot race.
        if (db.Database.IsSqlServer())
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT [IdPromotion] FROM [dbo].[tblPromotion] WITH (UPDLOCK, HOLDLOCK) WHERE [IdPromotion] = {promotionId}");
    }

    public async Task ReserveAsync(tblOrder order)
    {
        if (order.Promotion is not { } quote) return;
        await PromotionSchema.RequireAsync(db);
        var customerId = await PromotionCustomerIdentity.RequireOrderAsync(db, order);
        await LockAsync(quote.IdPromotion);
        await ExpireCashHoldsAsync(quote.IdPromotion);
        var existing = await db.Set<tblPromotionUsage>().FindAsync(order.IdOrder, quote.IdPromotion);
        if (existing != null) await db.Entry(existing).ReloadAsync();
        if (existing is { State: PromotionUsageState.Redeemed })
            throw new OrderValueException("Đơn đã ghi nhận lượt sử dụng; cần đối soát trước khi thanh toán thêm.");
        if (existing is { State: PromotionUsageState.Reserved })
        {
            if (existing.IdCustomer != customerId) throw new OrderValueException("Khách hàng của lượt giữ không khớp.");
            return; // Frozen entitlement survives subsequent catalog disable/limit reductions.
        }
        var program = await db.tblPromotion.Include(p => p.Branches).SingleAsync(p => p.IdPromotion == quote.IdPromotion);
        await db.Entry(program).ReloadAsync();
        if (order.Booking?.IdBranch is int branchId)
            order.Booking.Branch = (await db.tblBranch.SingleOrDefaultAsync(b => b.IdBranch == branchId))!;
        var closed=order.OrderType==OrderType.Delivery
            ?order.HasVoidMarker||order.TimeOut.HasValue||order.Delivery?.State is DeliveryState.Cancelled or DeliveryState.Failed
            :MomoSettlementService.IsClosed(order);
        if (order.PaymentTime.HasValue || closed || DateTime.UtcNow >= quote.QuoteExpiresAtUtc)
            throw new OrderValueException("Đơn hoặc báo giá không còn cho phép giữ lượt. Vui lòng áp dụng lại mã.");
        OrderPromotionService.AssertEligibleProgram(program, order, DateTime.UtcNow);
        await CheckAvailableAsync(quote.IdPromotion, customerId, order.IdOrder);
        if (await db.Set<tblPromotionUsage>().AnyAsync(u => u.IdOrder == order.IdOrder &&
            u.State != PromotionUsageState.Released && u.IdPromotion != quote.IdPromotion))
            throw new OrderValueException("Đơn đang có lượt sử dụng của mã khác; cần giải phóng đúng quy trình.");
        var now = DateTime.UtcNow;
        if (existing == null)
        {
            existing = new tblPromotionUsage { IdOrder = order.IdOrder, IdPromotion = quote.IdPromotion,
                IdCustomer = customerId, CreatedAtUtc = now };
            db.Set<tblPromotionUsage>().Add(existing);
        }
        if (existing.IdCustomer != customerId) throw new OrderValueException("Không được đổi khách hàng của lịch sử sử dụng.");
        existing.State = PromotionUsageState.Reserved;
        existing.UpdatedAtUtc = now;
        await db.SaveChangesAsync();
    }

    // Called exclusively from MarkOrderPaidAsync, after its existing payment/amount guards.
    internal async Task RedeemAsync(tblOrder order)
    {
        if (order.Promotion is not { } quote) return;
        await PromotionSchema.RequireAsync(db);
        if (db.Database.CurrentTransaction == null) throw new InvalidOperationException("Redemption requires the settlement transaction.");
        var usage = await db.Set<tblPromotionUsage>().FindAsync(order.IdOrder, quote.IdPromotion);
        if (usage?.State != PromotionUsageState.Reserved || usage.IdCustomer != order.IdCustomer ||
            order.IdCustomer != OrderBusinessContext.Resolve(order).CustomerId)
            throw new OrderValueException("Thanh toán khuyến mãi thiếu lượt giữ hợp lệ; cần đối soát.");
        usage.State = PromotionUsageState.Redeemed;
        usage.UpdatedAtUtc = DateTime.UtcNow;
    }

    // Only invoke after authorized cancellation, explicit removal/requote, or verified final
    // gateway failure. Unknown/Pending/received transactions never expire by quote age.
    public async Task ReleaseAsync(int orderId)
    {
        if (db.Database.CurrentTransaction == null) throw new InvalidOperationException("Release requires a transaction.");
        var paid = await db.tblOrder.AnyAsync(o => o.IdOrder == orderId && o.PaymentTime != null);
        if (paid) return;
        if(await PaymentLedgerStore.HasObligationAsync(db,orderId))return;
        if (await TenderStore.HasObligationAsync(db, orderId)) return;
        if (!(await PromotionSchema.ReadAsync(db)).Ready)
        {
            // Retain every existing snapshot/hold. No-promotion operations do not consume or release a quota.
            if (await db.tblOrderPromotion.AnyAsync(p => p.IdOrder == orderId))
                throw new PromotionSchemaUnavailableException();
            return;
        }
        if (await db.tblMomoPayment.AnyAsync(p => p.IdOrder == orderId &&
            (p.State != MomoPaymentState.Failed || p.TransId != null))) return;
        var rows = await db.Set<tblPromotionUsage>().Where(u => u.IdOrder == orderId && u.State == PromotionUsageState.Reserved).ToListAsync();
        foreach (var row in rows)
        {
            await LockAsync(row.IdPromotion);
            row.State = PromotionUsageState.Released;
            row.UpdatedAtUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync();
    }

    private async Task<int> OccupiedAsync(int promotionId, int? customerId, int? excludingOrder)
    {
        var now = DateTime.UtcNow;
        var ledgerHolds = await TenderStore.AvailableAsync(db)
            ? await db.PaymentTenders.Where(p => p.Order.Promotion != null && p.Order.Promotion.IdPromotion == promotionId && (p.State == TenderState.Succeeded || p.State == TenderState.Pending || p.State == TenderState.NeedsReview)).Select(p => p.IdOrder).Distinct().ToListAsync()
            : new List<int>();
        if(await PaymentLedgerStore.AvailableAsync(db))ledgerHolds.AddRange(await db.OrderPayments.Where(p=>p.Order.Promotion!=null&&p.Order.Promotion.IdPromotion==promotionId&&p.Status!=LedgerStatus.Failed&&p.Status!=LedgerStatus.Cancelled).Select(p=>p.IdOrder).Distinct().ToListAsync());
        var count = await db.Set<tblPromotionUsage>().CountAsync(u => u.IdPromotion == promotionId &&
            (!customerId.HasValue || u.IdCustomer == customerId) && u.IdOrder != excludingOrder && u.State != PromotionUsageState.Released &&
            !(u.State == PromotionUsageState.Reserved && u.Order.OrderType!=OrderType.Delivery && u.Order.PaymentTime == null && u.Order.Promotion != null &&
                u.Order.Promotion.QuoteExpiresAtUtc <= now && !ledgerHolds.Contains(u.IdOrder) && !db.tblMomoPayment.Any(p => p.IdOrder == u.IdOrder)));
        // Read legacy snapshots without backfilling production. Never assume a displayed Status
        // is payment evidence. Unknown paid records block limited promotions until reviewed.
        var legacy = await db.tblOrder.AsNoTracking().Include(o => o.Booking).ThenInclude(b => b.Customer)
            .Include(o => o.tblOrder_detail)
            .Where(o => o.Promotion != null && o.Promotion.IdPromotion == promotionId && o.IdOrder != excludingOrder &&
                !db.Set<tblPromotionUsage>().Any(u => u.IdOrder == o.IdOrder && u.IdPromotion == promotionId))
            .ToListAsync();
        var legacyIds = legacy.Select(o => o.IdOrder).ToArray();
        var payments = (await db.tblMomoPayment.AsNoTracking().Where(p => legacyIds.Contains(p.IdOrder)).ToListAsync()).ToLookup(p => p.IdOrder);
        foreach (var order in legacy)
        {
            var attempts = payments[order.IdOrder].ToList();
            var unresolved = attempts.Any(p => p.State != MomoPaymentState.Failed || p.TransId.HasValue);
            if (!order.PaymentTime.HasValue && attempts.Count > 0 && !unresolved) continue;
            var started = order.PaymentTime.HasValue || unresolved || order.Promotion!.ConfirmedAtUtc.HasValue ||
                order.PaymentMethod == "Thanh toán tại nhà hàng";
            if (!order.PaymentTime.HasValue && attempts.Count == 0 && !ledgerHolds.Contains(order.IdOrder) && order.Promotion!.QuoteExpiresAtUtc <= now) continue;
            if (!started || (order.HasVoidMarker && !order.PaymentTime.HasValue && !unresolved)) continue;
            if (order.Booking?.IdCustomer != order.IdCustomer || order.Booking?.Customer?.IdUser == null)
                throw new OrderValueException("Có lịch sử khuyến mãi chưa xác minh được khách hàng; cần đối soát trước khi dùng mã có giới hạn.");
            if (order.PaymentTime.HasValue)
            {
                var evidence = (await BookingFinancialEvidence.ReadAsync(db, settlement, order.Booking, [order]))[order.IdOrder];
                if (BookingOrderGuards.GetOrderReadiness(evidence) != OrderReadiness.Paid)
                    throw new OrderValueException("Có lịch sử thanh toán khuyến mãi chưa đủ bằng chứng; cần đối soát.");
            }
            if (!customerId.HasValue || order.IdCustomer == customerId) count++;
        }
        return count;
    }

    private async Task ExpireCashHoldsAsync(int promotionId)
    {
        var now = DateTime.UtcNow;
        var ledgerHolds = await TenderStore.AvailableAsync(db)
            ? await db.PaymentTenders.Where(p => p.Order.Promotion != null && p.Order.Promotion.IdPromotion == promotionId && (p.State == TenderState.Succeeded || p.State == TenderState.Pending || p.State == TenderState.NeedsReview)).Select(p => p.IdOrder).Distinct().ToListAsync()
            : new List<int>();
        if(await PaymentLedgerStore.AvailableAsync(db))ledgerHolds.AddRange(await db.OrderPayments.Where(p=>p.Order.Promotion!=null&&p.Order.Promotion.IdPromotion==promotionId&&p.Status!=LedgerStatus.Failed&&p.Status!=LedgerStatus.Cancelled).Select(p=>p.IdOrder).Distinct().ToListAsync());
        var expired = await db.Set<tblPromotionUsage>().Where(u => u.IdPromotion == promotionId &&
            u.State == PromotionUsageState.Reserved && u.Order.PaymentTime == null && u.Order.Promotion != null &&
            u.Order.Promotion.QuoteExpiresAtUtc <= now && u.Order.OrderType!=OrderType.Delivery && !ledgerHolds.Contains(u.IdOrder) && !db.tblMomoPayment.Any(p => p.IdOrder == u.IdOrder)).ToListAsync();
        foreach (var usage in expired)
        {
            usage.State = PromotionUsageState.Released;
            usage.UpdatedAtUtc = now;
        }
        await db.SaveChangesAsync();
    }
}
