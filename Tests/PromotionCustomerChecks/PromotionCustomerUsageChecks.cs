using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

internal static class PromotionCustomerUsageChecks
{
    private static int checks;
    internal static void Check(bool condition, string message)
    { if (!condition) throw new Exception("Promotion customer: " + message); checks++; }
    internal static async Task Reject(Func<Task> action, string message)
    { try { await action(); } catch (OrderValueException) { checks++; return; } throw new Exception("Expected rejection: " + message); }
    internal static async Task Fixtures(KDContext db)
    {
        db.Add(new tblRole { IdRole = 1, RoleName = "Customer" });
        for (int i = 1; i <= 3; i++) db.Add(new tblUser { IdUser = i, IdRole = 1, UserName = "isolated-" + i, Password = "fixture-not-a-real-account", IsActive = true });
        db.AddRange(new tblCustomer { IdCustomer = 1, IdUser = 1, IsActive = true }, new tblCustomer { IdCustomer = 2, IdUser = 2, IsActive = true },
            new tblBranch { IdBranch = 1, BranchName = "Fixture 1", IsActive = true }, new tblBranch { IdBranch = 2, BranchName = "Fixture 2", IsActive = true },
            new tblBooking_status { IdStatus = 1, StatusName = "Chờ xác nhận", isActive = true });
        db.Add(new tblPromotion { Code = "LIMIT", Name = "Fixture limit", DiscountType = PromotionDiscountType.Percentage, PercentValue = 10,
            ApplyToAllBranches = true, StartAtUtc = DateTime.UtcNow.AddDays(-1), EndAtUtc = DateTime.UtcNow.AddDays(1), IsActive = true, MaxUsesPerCustomer = 1,
            CreatedAtUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }
    internal static async Task<tblOrder> Order(KDContext db, int customer = 1, int branch = 1)
    {
        var booking = new tblBooking { IdBranch = branch, Branch = (await db.tblBranch.FindAsync(branch))!, IdCustomer = customer,
            Customer = (await db.tblCustomer.FindAsync(customer))!, IdStatus = 1, isActive = true, BookingDate = DateTime.Today };
        var order = new tblOrder { Booking = booking, IdCustomer = customer, OrderDate = DateTime.Now, Status = 1,
            PaymentMethod = "Chưa xác định", IsPristineDraft = false, TotalAmount = 100000, OriginalAmount = 100000 };
        order.tblOrder_detail.Add(new tblOrder_detail { Quantity = 1, PriceSale = 100000, OriginalPrice = 100000, Amount = 100000 });
        db.Add(order); await db.SaveChangesAsync(); return order;
    }
    private static ClaimsPrincipal User(int id) => new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, id.ToString())], "fixture"));
    internal static MomoSettlementService Settlement(KDContext db) => new(db, new LocalGateway(), new MembershipService(db));
    public static async Task RunAsync()
    {
        var options = new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("CustomerLimit-" + Guid.NewGuid())
            .ReplaceService<IDbContextTransactionManager, MemoryTransactions>().Options;
        await using var db = new MemoryDb(options);
        await Fixtures(db);
        await Reject(() => PromotionCustomerIdentity.RequireAsync(db, new ClaimsPrincipal()), "anonymous/expired session");
        Check(await PromotionCustomerIdentity.RequireAsync(db, User(1)) == 1, "backend linked customer");
        await Reject(() => PromotionCustomerIdentity.RequireAsync(db, User(3)), "no customer profile");
        var user = (await db.tblUser.FindAsync(1))!; user.IsActive = false; await db.SaveChangesAsync();
        await Reject(() => PromotionCustomerIdentity.RequireAsync(db, User(1)), "disabled account"); user.IsActive = true; await db.SaveChangesAsync();
        var settlement = Settlement(db); var usage = new PromotionUsageService(db, settlement); var service = new OrderPromotionService(db, settlement);
        var order = await Order(db); await service.ApplyAsync(order.IdOrder, "LIMIT");
        Check(await db.Set<tblPromotionUsage>().CountAsync() == 0, "apply/preview does not reserve");
        var promo = await db.tblPromotion.SingleAsync();
        await usage.CheckAvailableAsync(promo.IdPromotion, 1);
        await using (var tx = await PaymentTransaction.BeginAsync(db)) { await usage.ReserveAsync(order); await usage.ReserveAsync(order); await tx.CommitAsync(); }
        Check(await db.Set<tblPromotionUsage>().CountAsync() == 1, "one hold per order/program, repeat idempotent");
        Check((await db.Set<tblPromotionUsage>().SingleAsync()).State == PromotionUsageState.Reserved && !order.PaymentTime.HasValue, "unpaid not redeemed");
        await Reject(() => usage.CheckAvailableAsync(promo.IdPromotion, 1), "limit one with reserved hold");
        await usage.CheckAvailableAsync(promo.IdPromotion, 2); Check(true, "different customer independent");
        var across = await Order(db, branch: 2);
        await Reject(() => service.ApplyAsync(across.IdOrder, "LIMIT"), "same customer other branch blocked");
        // The InMemory provider has no rollback. Remove the failed quote explicitly in this fixture.
        if (across.Promotion != null) { db.Remove(across.Promotion); across.Promotion = null; await db.SaveChangesAsync(); }
        var pending = new tblMomoPayment { IdOrder = order.IdOrder, Order = order, RequestId = "fixture-pending", MomoOrderId = "fixture-pending", PartnerCode = "OFFLINE",
            OrderInfo = "fixture", ExtraData = "fixture", PaymentMethod = "Ví MoMo", Amount = 90000, OrderTotal = 100000, State = MomoPaymentState.Pending };
        db.Add(pending); await db.SaveChangesAsync();
        await using (var tx = await PaymentTransaction.BeginAsync(db)) { await usage.ReleaseAsync(order.IdOrder); await tx.CommitAsync(); }
        Check((await db.Set<tblPromotionUsage>().SingleAsync()).State == PromotionUsageState.Reserved, "pending never released");
        pending.State = MomoPaymentState.Failed; pending.ResultCode = 1006; await db.SaveChangesAsync();
        await using (var tx = await PaymentTransaction.BeginAsync(db)) { await usage.ReleaseAsync(order.IdOrder); await tx.CommitAsync(); }
        Check((await db.Set<tblPromotionUsage>().SingleAsync()).State == PromotionUsageState.Released, "verified failure releases");
        await using (var tx = await PaymentTransaction.BeginAsync(db))
        { await usage.ReserveAsync(order); order.TotalCost = order.AmountAfterPromotion; await settlement.MarkOrderPaidAsync(order, "Tiền mặt"); await tx.CommitAsync(); }
        Check((await db.Set<tblPromotionUsage>().SingleAsync()).State == PromotionUsageState.Redeemed, "cash redeems exact hold");
        await using (var tx = await PaymentTransaction.BeginAsync(db))
        { await usage.ReleaseAsync(order.IdOrder); await settlement.MarkOrderPaidAsync(order, "Tiền mặt"); await tx.CommitAsync(); }
        Check((await db.Set<tblPromotionUsage>().SingleAsync()).State == PromotionUsageState.Redeemed && await db.Set<tblPromotionUsage>().CountAsync() == 1, "paid immutable and idempotent");
        await Reject(() => usage.CheckAvailableAsync(promo.IdPromotion, 1), "redeemed one blocks next");
        promo.MaxUsesPerCustomer = 3; await db.SaveChangesAsync();
        for (var i = 0; i < 2; i++)
        {
            var extra = await Order(db, branch: i + 1); await service.ApplyAsync(extra.IdOrder, "LIMIT");
            await using var tx = await PaymentTransaction.BeginAsync(db); await usage.ReserveAsync(extra);
            extra.TotalCost = extra.AmountAfterPromotion; await settlement.MarkOrderPaidAsync(extra, "Tiền mặt"); await tx.CommitAsync();
        }
        Check(await db.Set<tblPromotionUsage>().CountAsync(u => u.State == PromotionUsageState.Redeemed) == 3, "three successful uses across bookings/branches");
        await Reject(() => usage.CheckAvailableAsync(promo.IdPromotion, 1), "fourth use denied");
        await Reject(() => usage.AssertLimitCanChangeAsync(promo.IdPromotion, 2), "admin cannot reduce below consumed/held quota");
        Check(await db.Set<tblPromotionUsage>().CountAsync(u => u.State == PromotionUsageState.Redeemed) == 3, "lower-limit rejection retains history");
        promo.MaxUsesPerCustomer = null; await db.SaveChangesAsync(); await usage.CheckAvailableAsync(promo.IdPromotion, 1); Check(true, "null means unlimited");
        var other = new tblPromotion { Code = "OTHER", Name = "Other code", DiscountType = PromotionDiscountType.Percentage, PercentValue = 5,
            ApplyToAllBranches = true, StartAtUtc = promo.StartAtUtc, EndAtUtc = promo.EndAtUtc, IsActive = true, MaxUsesPerCustomer = 1 };
        db.Add(other); await db.SaveChangesAsync(); await usage.CheckAvailableAsync(other.IdPromotion, 1); Check(true, "other promotion independent");
        var expire = await Order(db, customer: 2); await service.ApplyAsync(expire.IdOrder, "OTHER");
        await using (var tx = await PaymentTransaction.BeginAsync(db)) { await usage.ReserveAsync(expire); await tx.CommitAsync(); }
        expire.Promotion!.AppliedAtUtc = DateTime.UtcNow.AddHours(-1); expire.Promotion.QuoteExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1); await db.SaveChangesAsync();
        await usage.CheckAvailableAsync(other.IdPromotion, 2); Check(true, "expired cash-only hold no longer occupies quota");
        var replacement = await Order(db, customer: 2); await service.ApplyAsync(replacement.IdOrder, "OTHER");
        await using (var tx = await PaymentTransaction.BeginAsync(db)) { await usage.ReserveAsync(replacement); await tx.CommitAsync(); }
        Check((await db.Set<tblPromotionUsage>().FindAsync(expire.IdOrder, other.IdPromotion))!.State == PromotionUsageState.Released, "expired cash history retained as released");
        // Verify failure and success transitions through the existing authenticated callback
        // processor, not by setting Paid/Status flags in this test.
        PromotionMoney.ConfirmForPayment(replacement, DateTime.UtcNow);
        var request = new tblMomoPayment { IdOrder = replacement.IdOrder, Order = replacement, PartnerCode = "OFFLINE", RequestId = "usage-request",
            MomoOrderId = "usage-momo", OrderInfo = "usage", ExtraData = "usage", PaymentMethod = "Ví MoMo", OrderTotal = 100000, Amount = 95000 };
        db.Add(request); await db.SaveChangesAsync();
        var callback = new KD_Restaurant.Services.Models.MomoCallbackModel { PartnerCode = request.PartnerCode, RequestId = request.RequestId, OrderId = request.MomoOrderId,
            OrderInfo = request.OrderInfo, ExtraData = request.ExtraData, Amount = request.Amount, ResultCode = 1006, OrderType = "momo_wallet", Signature = "invalid" };
        Check(!await settlement.ProcessAsync(callback), "invalid callback cannot release hold");
        Check((await db.Set<tblPromotionUsage>().FindAsync(replacement.IdOrder, other.IdPromotion))!.State == PromotionUsageState.Reserved, "invalid callback leaves hold");
        callback.Signature = "offline-valid"; Check(await settlement.ProcessAsync(callback), "verified final failure accepted");
        Check((await db.Set<tblPromotionUsage>().FindAsync(replacement.IdOrder, other.IdPromotion))!.State == PromotionUsageState.Released, "verified failure releases through settlement service");
        await using (var tx = await PaymentTransaction.BeginAsync(db)) { await usage.ReserveAsync(replacement); await tx.CommitAsync(); }
        var retry = new tblMomoPayment { IdOrder = replacement.IdOrder, Order = replacement, PartnerCode = "OFFLINE", RequestId = "usage-retry", MomoOrderId = "usage-retry",
            OrderInfo = "usage", ExtraData = "usage", PaymentMethod = "Ví MoMo", OrderTotal = 100000, Amount = 95000 };
        db.Add(retry); await db.SaveChangesAsync();
        replacement.Promotion!.AppliedAtUtc = DateTime.UtcNow.AddHours(-2); replacement.Promotion.ConfirmedAtUtc = DateTime.UtcNow.AddHours(-2).AddMinutes(1);
        replacement.Promotion.QuoteExpiresAtUtc = DateTime.UtcNow.AddHours(-1); other.IsActive = false; other.MaxUsesPerCustomer = 1; await db.SaveChangesAsync();
        await Reject(() => usage.CheckAvailableAsync(other.IdPromotion, 2), "expired quote does not release pending MoMo");
        callback.RequestId = retry.RequestId; callback.OrderId = retry.MomoOrderId; callback.ResultCode = 0; callback.TransId = 44444;
        Check(await settlement.ProcessAsync(callback), "late success uses frozen entitlement despite catalog disabled");
        Check(replacement.PaymentTime.HasValue && (await db.Set<tblPromotionUsage>().FindAsync(replacement.IdOrder, other.IdPromotion))!.State == PromotionUsageState.Redeemed,
            "successful receipt redeems hold");
        Check(await settlement.ProcessAsync(callback), "duplicate success acknowledged");
        Check(await db.Set<tblPromotionUsage>().CountAsync(u => u.IdOrder == replacement.IdOrder && u.State == PromotionUsageState.Redeemed) == 1, "duplicate callback does not add redeemed history");
        await using (var tx = await PaymentTransaction.BeginAsync(db)) { await usage.ReleaseAsync(replacement.IdOrder); await tx.CommitAsync(); }
        Check((await db.Set<tblPromotionUsage>().FindAsync(replacement.IdOrder, other.IdPromotion))!.State == PromotionUsageState.Redeemed, "paid MoMo cannot release");
        // Releasing a held cash quote as part of an already-authorized cancellation retains history.
        other.IsActive = true; await db.SaveChangesAsync();
        var cancelled = await Order(db); await service.ApplyAsync(cancelled.IdOrder, "OTHER");
        await using (var tx = await PaymentTransaction.BeginAsync(db)) { await usage.ReserveAsync(cancelled); await usage.ReleaseAsync(cancelled.IdOrder); await tx.CommitAsync(); }
        Check((await db.Set<tblPromotionUsage>().FindAsync(cancelled.IdOrder, other.IdPromotion))!.State == PromotionUsageState.Released, "authorized unpaid cancellation retains released row");
        Console.WriteLine($"PASS: {checks} per-customer identity/hold/limit/settlement assertions; isolated InMemory (not SQL concurrency evidence).");
    }
}
