using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KD_Restaurant.Services;

// Explicit owner-approved, one-order exception. Never used by normal cancellation.
public sealed class InternalTestOrder3043Cancellation(KDContext db, IConfiguration configuration)
{
    public const int OrderId = 3043, BookingId = 3053, ActorId = 11;
    public const string Reason = "Đơn thử nghiệm nội bộ – không tiếp tục sử dụng.";
    public const string Confirmation = "HUY DON THU NGHIEM 3043";

    internal const string AdditionalSandboxReason = "[Demo Sandbox đóng riêng] Theo phê duyệt chủ dự án; giữ nguyên Pending, chưa kết luận kết quả thanh toán.";

    // The VNPAY branch remains limited to the two proven Sandbox attempts.
    internal static bool HasAdditionalSandboxAuditShape(bool development, tblBooking booking,
        tblOrder order, bool auditMatches, IReadOnlyList<OrderPayment> ledger,
        IReadOnlyList<VnpayPayment> providers)
    {
        if (!development || !auditMatches || !OrderVoidPolicy.HasCompleteAudit(order) ||
            order.VoidedByUserId != ActorId || order.VoidReason != AdditionalSandboxReason ||
            order.IdBooking != booking.IdBooking || order.IdCustomer != booking.IdCustomer ||
            booking.isActive || booking.IdStatus != 3 || booking.PrePayment.GetValueOrDefault() != 0 ||
            order.Status != 1 || order.PaymentTime.HasValue || order.TotalCost.HasValue || order.TimeOut.HasValue ||
            order.RedeemAmount.GetValueOrDefault() != 0 || order.PointsRedeemed.GetValueOrDefault() != 0 ||
            order.PointsEarned.GetValueOrDefault() != 0 || order.Promotion != null || ledger.Count != 1)
            return false;
        var serving = order.IdOrder == 4055 && booking.IdBooking == 4067 && booking.IdBranch == 2 &&
            booking.IdTable == 7 && order.IdTable == 7 && order.TotalAmount == 600000 &&
            booking.ServiceStartedAtUtc.HasValue && booking.ServiceEndedAtUtc == order.VoidedAtUtc &&
            booking.FinishedByUserId == ActorId && order.TimeIn.HasValue;
        var reserved = order.IdOrder == 4057 && booking.IdBooking == 4069 && booking.IdBranch == 1 &&
            booking.IdTable == null && order.IdTable == null && order.TotalAmount == 444000 &&
            booking.ServiceStartedAtUtc == null && booking.ServiceEndedAtUtc == null &&
            booking.FinishedByUserId == null && order.TimeIn == null;
        if (!serving && !reserved) return false;
        var receipt = ledger[0];
        var receiptId = serving ? new Guid("5970f713-7a93-4290-8307-8d21bc95e443")
            : new Guid("1e6cdf51-53b5-444d-a3b1-d36230d8c0ef");
        var providerId = serving ? new Guid("dbdca1b8-02b8-4a23-9ba9-50dc330999e7")
            : new Guid("7bcb2f58-73a1-4235-8344-5ef61efd0448");
        var matches = providers.Where(v => v.OrderPaymentId == receiptId).ToArray();
        // A genuine late receipt remains visible as NeedsReview; it must not reopen the Order.
        return receipt.Id == receiptId && receipt.IdOrder == order.IdOrder &&
            receipt.PaymentProvider == LedgerProvider.Vnpay && receipt.PaymentMethod == LedgerMethod.Vnpay &&
            receipt.Status is (LedgerStatus.Pending or LedgerStatus.Failed or LedgerStatus.NeedsReview or LedgerStatus.ReceivedUnallocated) &&
            !receipt.ConfirmedAtUtc.HasValue && receipt.Amount == order.PayableAmount &&
            receipt.GoodsSnapshot == order.TotalAmount && receipt.PromotionSnapshot == 0 &&
            receipt.RedeemSnapshot == 0 && receipt.PointsSnapshot == 0 && receipt.PayableSnapshot == order.PayableAmount &&
            matches.Length == 1 && matches[0].Id == providerId && matches[0].Environment == "Sandbox" &&
            VnpayStore.Matches(receipt, matches[0]);
    }

    internal const string AdditionalMomoDemoReason = "[Đơn kiểm thử đã xác nhận] Chủ dự án xác nhận Order 4043 / Booking 4053 / MoMo 2 là dữ liệu đồ án; đóng đơn, giữ nguyên kết quả provider.";

    internal static bool HasAdditionalMomoAuditShape(bool development, tblBooking booking,
        tblOrder order, bool auditMatches, IReadOnlyList<tblMomoPayment> receipts)
    {
        if (!development || !auditMatches || receipts.Count != 1 || order.IdOrder != 4043 ||
            order.IdBooking != 4053 || booking.IdBooking != 4053 || booking.IdBranch != 2 ||
            order.IdCustomer != 2032 || booking.IdCustomer != order.IdCustomer ||
            booking.isActive || booking.IdStatus != 3 || booking.IdTable.HasValue || order.IdTable.HasValue ||
            booking.ServiceStartedAtUtc.HasValue || booking.ServiceEndedAtUtc.HasValue || booking.FinishedByUserId.HasValue ||
            booking.PrePayment.GetValueOrDefault() != 0 || order.Status != 1 || order.TimeIn.HasValue ||
            order.TimeOut.HasValue || order.PaymentTime.HasValue || order.TotalCost.HasValue ||
            order.TotalAmount != 535000 || order.OriginalAmount != 640000 || order.PayableAmount != 481500 ||
            order.RedeemAmount.GetValueOrDefault() != 0 || order.PointsRedeemed.GetValueOrDefault() != 0 ||
            order.PointsEarned.GetValueOrDefault() != 0 || order.VoidedByUserId != ActorId ||
            !OrderVoidPolicy.HasCompleteAudit(order) || order.VoidReason != AdditionalMomoDemoReason ||
            order.Promotion is not { IdPromotion: 1, DiscountAmount: 53500 })
            return false;
        var receipt = receipts[0];
        if (receipt.Id != 2 || receipt.IdOrder != 4043 || receipt.Amount != 481500 ||
            !BookingWorkflowJournal.ReceiptMatches(receipt, order)) return false;
        return receipt.State switch
        {
            MomoPaymentState.Pending => receipt.TransId == null && receipt.ResultCode == null && receipt.CompletedAt == null,
            MomoPaymentState.Failed => receipt.TransId == null,
            MomoPaymentState.PaymentReceived or MomoPaymentState.NeedsReview => receipt.TransId > 0 &&
                receipt.CompletedAt.HasValue && KD_Restaurant.Services.Models.MomoResultCodes.IsSuccess(receipt.ResultCode),
            _ => false
        };
    }

    internal static bool HasAuditShape(tblBooking booking, tblOrder order, bool auditMatches) =>
        auditMatches && order.IdOrder == OrderId && order.IdBooking == BookingId && booking.IdBooking == BookingId &&
        booking.IdBranch == 1 && booking.IdTable == 2 && order.IdTable == 2 &&
        BookingOrderGuards.GetBookingLifecycle(booking) == BookingLifecycle.Cancelled &&
        booking.ServiceStartedAtUtc.HasValue && booking.ServiceEndedAtUtc == order.VoidedAtUtc &&
        booking.FinishedByUserId == ActorId && OrderVoidPolicy.HasCompleteAudit(order) &&
        order.VoidedByUserId == ActorId && order.VoidReason == Reason &&
        order.Status == 1 && order.PaymentTime == null && order.TotalCost == null && order.TimeOut == null &&
        order.PointsEarned.GetValueOrDefault() == 0;

    public async Task CancelAsync(int actorId, int orderId, int bookingId, string? confirmation)
    {
        if (actorId != ActorId || orderId != OrderId || bookingId != BookingId || confirmation != Confirmation ||
            !configuration.GetSection("Security:SuperAdminUserIds").GetChildren().Any(c => c.Value == ActorId.ToString()))
            throw new InvalidOperationException("Ngoại lệ chỉ dành cho Super Admin 11, Order 3043 / Booking 3053 và xác nhận chính xác.");
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction != null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Cần SQL Server và context riêng không có thay đổi/transaction đang mở.");
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var identity = db.Database.GetDbConnection().CreateCommand();
            identity.CommandText = "SELECT CASE WHEN CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))=N'KHACDUC204\\SQLEXPRESS' AND DB_NAME()=N'KD_Restaurant' AND DATABASEPROPERTYEX(DB_NAME(),'Status')=N'ONLINE' AND @@TRANCOUNT=0 THEN 1 ELSE 0 END";
            if (Convert.ToInt32(await identity.ExecuteScalarAsync()) != 1)
                throw new InvalidOperationException("Sai server/database hoặc trạng thái kết nối.");
            await using var transaction = await PaymentTransaction.BeginAsync(db);
            await PaymentTransaction.LockBookingAsync(db, BookingId);
            await PaymentTransaction.LockBookingOrdersAsync(db, BookingId);
            var actorValid = await db.tblUser.AnyAsync(u => u.IdUser == ActorId && u.IsActive && u.Role != null && u.Role.RoleName == "Admin");
            var booking = await db.tblBooking.Include(b => b.Branch).SingleAsync(b => b.IdBooking == BookingId);
            var orders = await db.tblOrder.Include(o => o.tblOrder_detail).Where(o => o.IdBooking == BookingId).ToListAsync();
            var order = orders.SingleOrDefault(o => o.IdOrder == OrderId);
            if (!actorValid || orders.Count != 1 || order == null || booking.IdBranch != 1 || booking.Branch?.IsActive != true ||
                order.IdBooking != BookingId || order.IdCustomer != booking.IdCustomer || booking.IdTable != 2 || order.IdTable != 2 ||
                BookingOrderGuards.GetBookingLifecycle(booking) != BookingLifecycle.Serving ||
                !booking.ServiceStartedAtUtc.HasValue || booking.ServiceEndedAtUtc.HasValue || booking.FinishedByUserId.HasValue ||
                booking.PrePayment.GetValueOrDefault() != 0 || order.HasVoidMarker || order.PaymentTime.HasValue ||
                order.TotalCost.HasValue || order.TimeOut.HasValue || !order.TimeIn.HasValue || order.Status != 1 ||
                order.PointsEarned.GetValueOrDefault() != 0 || order.IsPristineDraft != false)
                throw new InvalidOperationException("Trạng thái Order/Booking đã thay đổi; không thực hiện ngoại lệ.");
            var payments = await db.tblMomoPayment.AsNoTracking().Where(p => p.IdOrder == OrderId).ToListAsync();
            if (payments.Count != 1 || payments[0].Id != 1 || payments[0].State != MomoPaymentState.Pending ||
                payments[0].TransId.HasValue || payments[0].ResultCode.HasValue || payments[0].CompletedAt.HasValue ||
                payments[0].Amount != 303000 || payments[0].OrderTotal != 341000 || payments[0].RedeemAmount != 38000 ||
                payments[0].RedeemPoints != 38 || order.TotalAmount != 341000 || order.OriginalAmount != 360000 ||
                order.RedeemAmount != 38000 || order.PointsRedeemed != 38 || order.tblOrder_detail.Count != 3 ||
                !order.tblOrder_detail.Select(d => d.Id).Order().SequenceEqual(new[] { 3058, 3059, 3060 }))
                throw new InvalidOperationException("Payment/snapshot không còn đúng bằng chứng được phê duyệt.");
            OrderMoney.AssertInvariant(order, order.tblOrder_detail, 1000);
            if (await db.tblPointHistory.AnyAsync(h => h.ReferenceId == OrderId) ||
                await db.BookingCancellations.AnyAsync(c => c.BookingId == BookingId) ||
                await db.tblOrder_cancelled.AnyAsync(c => c.IdOrder == OrderId) ||
                await db.tblOrderPromotion.AnyAsync(p => p.IdOrder == OrderId) ||
                await db.tblPromotionUsage.AnyAsync(p => p.IdOrder == OrderId))
                throw new InvalidOperationException("Đã có điểm/audit/khuyến mãi ngoài phạm vi ngoại lệ; dừng để kiểm tra.");
            if (await TenderStore.AvailableAsync(db) && await db.PaymentTenders.AnyAsync(p => p.IdOrder == OrderId))
                throw new InvalidOperationException("Có nghĩa vụ thanh toán khác; không hủy.");
            await PaymentTransaction.LockTableAsync(db, 2);
            var table = await db.tblTables.Include(t => t.Area).SingleAsync(t => t.IdTable == 2);
            var available = await db.tblTable_status.Where(s => s.isActive && s.StatusName != null &&
                s.StatusName.ToLower().Contains("trống")).Select(s => s.IdStatus).ToListAsync();
            if (!table.isActive || table.TableName != "T1-02" || table.Area?.IdBranch != 1 || table.IdStatus != 3 ||
                available.Count != 1 || await db.tblBooking.AnyAsync(b => b.IdTable == 2 && b.IdBooking != BookingId && b.isActive))
                throw new InvalidOperationException("Bàn/trạng thái bàn không nhất quán; không giải phóng.");
            var protectedHash = await ProtectedHashAsync();
            var now = DateTime.UtcNow;
            order.VoidedAtUtc = now; order.VoidedByUserId = ActorId; order.VoidReason = Reason;
            booking.isActive = false; booking.IdStatus = 3;
            booking.ServiceEndedAtUtc = now; booking.FinishedByUserId = ActorId;
            table.IdStatus = available[0];
            db.BookingCancellations.Add(new BookingCancellation { BookingId = BookingId, CancelledByUserId = ActorId, CancelledAtUtc = now, Reason = Reason });
            db.tblOrder_cancelled.Add(new tblOrder_cancelled { IdOrder = OrderId, CancelledBy = ActorId, CancelledTime = BookingSchedule.VietnamTime(now), Description = Reason });
            await db.SaveChangesAsync();
            await db.Entry(order).ReloadAsync(); await db.Entry(booking).ReloadAsync(); await db.Entry(table).ReloadAsync();
            var auditMatches = await db.BookingCancellations.AnyAsync(c => c.BookingId == BookingId && c.CancelledByUserId == ActorId && c.CancelledAtUtc == order.VoidedAtUtc && c.Reason == Reason);
            if (!HasAuditShape(booking, order, auditMatches) || table.IdStatus != available[0] ||
                await db.tblMomoPayment.AnyAsync(p => p.IdOrder == OrderId && (p.Id != 1 || p.State != MomoPaymentState.Pending || p.TransId != null || p.ResultCode != null || p.CompletedAt != null)) ||
                await db.tblPointHistory.AnyAsync(h => h.ReferenceId == OrderId))
                throw new InvalidOperationException("Hậu kiểm không đạt; transaction sẽ rollback.");
            if (await ProtectedHashAsync() != protectedHash)
                throw new InvalidOperationException("Dữ liệu được bảo vệ đã thay đổi; rollback toàn bộ.");
            await transaction.CommitAsync();
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private async Task<string> ProtectedHashAsync()
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = """
SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT
 (SELECT * FROM dbo.tblMomoPayment WHERE IdOrder IN (3043,4043) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Payments,
 (SELECT * FROM dbo.tblOrder_detail WHERE IdOrder IN (3043,4043) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Details,
 (SELECT * FROM dbo.tblOrder WHERE IdOrder=4043 FOR JSON PATH,INCLUDE_NULL_VALUES) ProtectedOrder,
 (SELECT * FROM dbo.tblBooking WHERE IdBooking=4053 FOR JSON PATH,INCLUDE_NULL_VALUES) ProtectedBooking,
 (SELECT * FROM dbo.tblMembershipCard WHERE IdCustomer=(SELECT IdCustomer FROM dbo.tblOrder WHERE IdOrder=3043) ORDER BY IdCard FOR JSON PATH,INCLUDE_NULL_VALUES) Cards,
 (SELECT * FROM dbo.tblPointHistory WHERE ReferenceId IN (3043,4043) ORDER BY IdHistory FOR JSON PATH,INCLUDE_NULL_VALUES) Points,
 (SELECT * FROM dbo.tblOrderPromotion WHERE IdOrder IN (3043,4043) ORDER BY IdOrder FOR JSON PATH,INCLUDE_NULL_VALUES) Promotions,
 (SELECT IdOrder,IdCustomer,IdBooking,IdTable,IdUser,OrderDate,TimeIn,TimeOut,TotalCost,OriginalAmount,TotalAmount,RedeemAmount,PointsRedeemed,PointsEarned,PaymentMethod,PaymentTime,Status,IsPristineDraft FROM dbo.tblOrder WHERE IdOrder=3043 FOR JSON PATH,INCLUDE_NULL_VALUES) FinancialSnapshot
 FOR JSON PATH,INCLUDE_NULL_VALUES)),2)
""";
        return (string)(await command.ExecuteScalarAsync())!;
    }
}
