using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services;

public sealed class TenderPaymentService(KDContext db, AccessControl access, PaymentDemoGate gate,
    MomoSettlementService settlement, TimeProvider clock, ILogger<TenderPaymentService> logger)
{
    public const string DemoPrefix = "DEMO / ";
    public static readonly TimeSpan CorrectionWindow = TimeSpan.FromMinutes(60);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private async Task<tblOrder> AuthorizedAsync(ClaimsPrincipal caller, int orderId, bool adjustment)
    {
        if (!await access.RouteAsync(caller, "PaymentDesk", adjustment ? "Adjust" : "Collect"))
            throw new UnauthorizedAccessException("Bạn chưa được cấp quyền thao tác thanh toán này.");
        var branches = await access.BranchesAsync(caller);
        return await db.tblOrder.Include(o => o.Booking).ThenInclude(b => b.Customer).Include(o => o.tblOrder_detail)
            .SingleOrDefaultAsync(o => o.IdOrder == orderId && branches.Any(b => b.IdBranch == o.Booking.IdBranch))
            ?? throw new UnauthorizedAccessException("Không có quyền truy cập đơn tại chi nhánh này.");
    }
    private async Task RequireAsync()
    {
        if (!gate.Allows(db)) throw new UnauthorizedAccessException("ATM TEST chỉ dành cho database demo cô lập được cấu hình, không hoạt động trên Production/database thật.");
        if (!await TenderStore.AvailableAsync(db)) throw new OrderValueException("Chưa triển khai cấu trúc từng khoản thu và lịch sử điều chỉnh; cần review schema riêng.");
    }
    public async Task CollectAsync(ClaimsPrincipal caller, int orderId, int cash, int atm, Guid requestKey)
    {
        await RequireAsync();
        if (requestKey == Guid.Empty || cash < 0 || atm < 0 || (long)cash + atm <= 0) throw new OrderValueException("Số tiền và mã yêu cầu không hợp lệ.");
        await using var tx = await PaymentTransaction.BeginAsync(db);
        await PaymentTransaction.LockOrderAsync(db, orderId);
        var order = await AuthorizedAsync(caller, orderId, false);
        await PaymentLedgerStore.RequireLegacyAsync(db,orderId);
        var actor = (await access.CurrentAsync(caller))!.IdUser;
        var repeated = await db.PaymentTenders.Where(p => p.RequestKey == requestKey).ToListAsync();
        if (repeated.Count != 0)
        {
            if (repeated.Any(p => p.IdOrder != orderId || p.CreatedByUserId != actor) ||
                repeated.Where(p => p.Method == TenderMethod.Cash).Sum(p => (long)p.Amount) != cash ||
                repeated.Where(p => p.Method == TenderMethod.AtmTest).Sum(p => (long)p.Amount) != atm)
                throw new OrderValueException("Mã yêu cầu đã dùng cho nội dung khác.");
            await tx.CommitAsync(); return;
        }
        if (order.PaymentTime.HasValue || MomoSettlementService.IsClosed(order) || order.Booking.PrePayment.GetValueOrDefault() != 0)
            throw new OrderValueException("Đơn đã thanh toán/kết thúc hoặc còn khoản trả trước cần đối soát.");
        OrderMoney.AssertInvariant(order, order.tblOrder_detail, settlement.RedeemUnitVnd);
        if (order.tblOrder_detail.Count == 0 || order.TotalCost.HasValue || order.PointsEarned.GetValueOrDefault() != 0)
            throw new OrderValueException("Chưa đủ bằng chứng để bắt đầu thu tiền.");
        if (await db.tblPointHistory.AnyAsync(p => p.ReferenceId == orderId) ||
            await db.tblMomoPayment.AnyAsync(p => p.IdOrder == orderId && (p.State != MomoPaymentState.Failed || p.TransId != null)))
            throw new OrderValueException("Đơn có giao dịch/điểm cần đối soát; không trộn với ATM TEST.");
        var tenders = await db.PaymentTenders.Where(p => p.IdOrder == orderId).ToListAsync();
        if (tenders.Any(p => p.State is TenderState.Pending or TenderState.NeedsReview))
            throw new OrderValueException("Đang có khoản chờ xử lý; không thu thêm hoặc đổi đơn.");
        if (tenders.Where(p => TenderStore.Occupies(p.State)).Any(p => !TenderStore.Matches(p, order)))
            throw new OrderValueException("Snapshot khoản thu không khớp đơn, cần đối soát.");
        var collected = tenders.Where(p => p.State == TenderState.Succeeded).Sum(p => (long)p.Amount);
        var readiness = BookingOrderGuards.GetOrderReadiness((await BookingFinancialEvidence.ReadAsync(db, settlement, order.Booking, [order]))[orderId]);
        if (readiness != OrderReadiness.Open && !(readiness == OrderReadiness.Pending && collected > 0))
            throw new OrderValueException("Chưa đủ bằng chứng đơn mở hoặc khoản thu một phần hợp lệ; cần đối soát.");
        if ((long)cash + atm > order.PayableAmount - collected) throw new OrderValueException("Số tiền vượt số còn phải thu.");
        await new PromotionUsageService(db, settlement).ReserveAsync(order);
        PromotionMoney.ConfirmForPayment(order, Now, acceptFrozenQuote: collected > 0);
        foreach (var (method, amount) in new[] { (TenderMethod.Cash, cash), (TenderMethod.AtmTest, atm) }.Where(p => p.Item2 > 0))
        {
            var state = method == TenderMethod.Cash ? TenderState.Succeeded : gate.Outcome();
            var receipt = new tblPaymentTender { Id = Guid.NewGuid(), IdOrder = orderId, RequestKey = requestKey,
                Reference = "ATM-DEMO-" + Guid.NewGuid().ToString("N"), Method = method, State = state, IsTest = true,
                Amount = amount, GoodsSnapshot = order.TotalAmount!.Value, PromotionSnapshot = order.PromotionDiscountAmount,
                RedeemSnapshot = order.RedeemAmount.GetValueOrDefault(), PointsSnapshot = order.PointsRedeemed.GetValueOrDefault(),
                PayableSnapshot = order.PayableAmount, CreatedAtUtc = Now, SucceededAtUtc = state == TenderState.Succeeded ? Now : null, CreatedByUserId = actor };
            db.Add(receipt); tenders.Add(receipt);
        }
        await db.SaveChangesAsync();
        await CompleteAsync(order, tenders);
        await tx.CommitAsync();
        logger.LogInformation("DEMO tender recorded for Order {OrderId}, request {RequestKey}; no bank transaction", orderId, requestKey);
    }
    public async Task ResolveAsync(ClaimsPrincipal caller, int orderId, Guid paymentId)
    {
        await RequireAsync(); await using var tx = await PaymentTransaction.BeginAsync(db);
        await PaymentTransaction.LockOrderAsync(db, orderId);
        var order = await AuthorizedAsync(caller, orderId, false);
        await PaymentLedgerStore.RequireLegacyAsync(db,orderId);
        var rows = await db.PaymentTenders.Where(p => p.IdOrder == orderId).ToListAsync();
        var payment = rows.SingleOrDefault(p => p.Id == paymentId) ?? throw new OrderValueException("Không tìm thấy khoản thu thuộc đơn.");
        if (payment.State != TenderState.Pending) { await tx.CommitAsync(); return; }
        if (order.PaymentTime.HasValue || MomoSettlementService.IsClosed(order) || rows.Where(p => TenderStore.Occupies(p.State)).Any(p => !TenderStore.Matches(p, order)))
            throw new OrderValueException("Không thể xác nhận khoản thu không còn khớp đơn.");
        OrderMoney.AssertInvariant(order, order.tblOrder_detail, settlement.RedeemUnitVnd);
        payment.State = gate.Outcome();
        payment.SucceededAtUtc = payment.State == TenderState.Succeeded ? Now : null;
        await db.SaveChangesAsync(); await CompleteAsync(order, rows); await tx.CommitAsync();
    }
    private async Task CompleteAsync(tblOrder order, IReadOnlyCollection<tblPaymentTender> rows)
    {
        if (await db.tblMomoPayment.AnyAsync(p => p.IdOrder == order.IdOrder && (p.State != MomoPaymentState.Failed || p.TransId != null)))
            throw new OrderValueException("Có giao dịch MoMo cần đối soát; không trộn hoặc tự ghi Paid bằng khoản demo.");
        var received = rows.Where(p => p.State == TenderState.Succeeded).Sum(p => (long)p.Amount);
        if (received > order.PayableAmount) throw new OrderValueException("Khoản thu vượt nghĩa vụ; cần đối soát.");
        if (received == order.PayableAmount && !rows.Any(p => p.State is TenderState.Pending or TenderState.NeedsReview))
        {
            if (order.Booking.IdCustomer is int customer) await PaymentTransaction.LockCardAsync(db, customer);
            var methods = rows.Where(p => p.State == TenderState.Succeeded).Select(p => p.Method).Distinct().ToArray();
            await settlement.MarkOrderPaidAsync(order, DemoPrefix + (methods.Length == 2 ? "Tiền mặt + ATM TEST" : methods[0] == TenderMethod.Cash ? "Tiền mặt" : "ATM TEST"),
                BookingSchedule.VietnamTime(Now));
        }
        else if (received == 0 && !rows.Any(p => p.State is TenderState.Pending or TenderState.NeedsReview))
            await new PromotionUsageService(db, settlement).ReleaseAsync(order.IdOrder);
    }
    public async Task AdjustAsync(ClaimsPrincipal caller, int orderId, Guid paymentId, TenderMethod method,
        int expectedRevision, Guid requestKey, string reason, string? evidence)
    {
        await RequireAsync();
        if (!Enum.IsDefined(method) || expectedRevision < 0 || expectedRevision == int.MaxValue || requestKey == Guid.Empty || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500 || evidence?.Length > 200)
            throw new OrderValueException("Phương thức, lý do hoặc mã yêu cầu không hợp lệ.");
        await using var tx = await PaymentTransaction.BeginAsync(db); await PaymentTransaction.LockOrderAsync(db, orderId);
        var order = await AuthorizedAsync(caller, orderId, true); var actor = (await access.CurrentAsync(caller))!.IdUser;
        var prior = await db.PaymentMethodAdjustments.SingleOrDefaultAsync(p => p.RequestKey == requestKey);
        if (prior != null)
        {
            if (prior.IdOrder != orderId || prior.PaymentId != paymentId || prior.ActorId != actor || prior.AfterMethod != method ||
                prior.Reason != reason.Trim() || prior.EvidenceReference != evidence || prior.Revision != expectedRevision + 1)
                throw new OrderValueException("Mã điều chỉnh trùng nhưng nội dung khác.");
            await tx.CommitAsync(); return;
        }
        var row = await db.PaymentTenders.SingleOrDefaultAsync(p => p.Id == paymentId && p.IdOrder == orderId)
            ?? throw new OrderValueException("Không tìm thấy khoản thu thuộc đơn.");
        if (row.State != TenderState.Succeeded || !row.SucceededAtUtc.HasValue || !row.IsTest || Now < row.SucceededAtUtc || Now > row.SucceededAtUtc.Value.Add(CorrectionWindow))
            throw new OrderValueException("Chỉ điều chỉnh khoản thành công có bằng chứng UTC trong 60 phút.");
        var proof = (await BookingFinancialEvidence.ReadAsync(db, settlement, order.Booking, [order]))[orderId];
        if (BookingOrderGuards.GetOrderReadiness(proof) != OrderReadiness.Paid)
            throw new OrderValueException("Order chưa đủ bằng chứng Paid hoặc còn khoản cần đối soát.");
        var last = await db.PaymentMethodAdjustments.Where(p => p.PaymentId == paymentId).OrderByDescending(p => p.Revision).FirstOrDefaultAsync();
        if ((last?.Revision ?? 0) != expectedRevision) throw new OrderValueException("Đã có điều chỉnh khác. Hãy tải lại trước khi sửa tiếp.");
        var before = last?.AfterMethod ?? row.Method;
        if (before == method) throw new OrderValueException("Phương thức mới phải khác phương thức kế toán hiện tại.");
        db.Add(new tblPaymentMethodAdjustment { Id = Guid.NewGuid(), PaymentId = row.Id, IdOrder = orderId,
            RequestKey = requestKey, Revision = expectedRevision + 1, BeforeMethod = before, AfterMethod = method,
            Amount = row.Amount, ActorId = actor, CreatedAtUtc = Now, Reason = reason.Trim(), EvidenceReference = evidence,
            BeforeState = row.State, AfterState = row.State });
        await db.SaveChangesAsync(); await tx.CommitAsync();
        logger.LogInformation("DEMO accounting classification audit appended for tender {PaymentId}, revision {Revision}", paymentId, expectedRevision + 1);
    }
}
