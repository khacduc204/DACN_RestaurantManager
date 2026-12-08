-- Owner explicitly confirmed Order 4043 / Booking 4053 / MoMo 2 as graduation test data.
-- One-time closure only. No provider failure/success is asserted; Pending stays Pending.
-- Requires the exact Development-only audit classifier exception. No emails are enqueued.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 10000;
IF @@TRANCOUNT<>0 OR DB_NAME()<>N'KD_Restaurant'
 OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS'
 OR CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))<>N'ONLINE'
 THROW 51000,'Wrong target, offline or existing transaction.',1;
DECLARE @Backup nvarchar(4000)=N'C:\Program Files\Microsoft SQL Server\MSSQL16.SQLEXPRESS\MSSQL\Backup\KD_Restaurant_Pre_VoidDemo4043_20261202_112328900_0DE98405BDAF4060981E2E652C5EA8B6.bak';
IF NOT EXISTS(SELECT 1 FROM msdb.dbo.backupset b JOIN msdb.dbo.backupmediafamily f
 ON f.media_set_id=b.media_set_id WHERE f.physical_device_name=@Backup AND b.database_name=N'KD_Restaurant'
 AND b.type='D' AND b.is_copy_only=1 AND b.has_backup_checksums=1 AND b.backup_finish_date>=DATEADD(hour,-1,GETDATE()))
 THROW 51001,'Required new checked backup missing.',1;
RESTORE VERIFYONLY FROM DISK=@Backup WITH CHECKSUM;
DECLARE @Now datetime2(7)=SYSUTCDATETIME(),@Actor int=11;
DECLARE @Reason nvarchar(255)=N'[Đơn kiểm thử đã xác nhận] Chủ dự án xác nhận Order 4043 / Booking 4053 / MoMo 2 là dữ liệu đồ án; đóng đơn, giữ nguyên kết quả provider.';
DECLARE @Before varbinary(32),@After varbinary(32);
DECLARE @ProtectedSql nvarchar(max)=N'SELECT @Digest=HASHBYTES(''SHA2_256'',(SELECT
 (SELECT * FROM dbo.tblOrder WHERE IdOrder IN(4055,4057) ORDER BY IdOrder FOR JSON PATH,INCLUDE_NULL_VALUES) AlreadyVoidedOrders,
 (SELECT * FROM dbo.tblBooking WHERE IdBooking IN(4067,4069,4066) ORDER BY IdBooking FOR JSON PATH,INCLUDE_NULL_VALUES) OtherBookings,
 (SELECT * FROM dbo.tblOrder WHERE IdBooking=4066 ORDER BY IdOrder FOR JSON PATH,INCLUDE_NULL_VALUES) ProtectedBookingOrders,
 (SELECT * FROM dbo.tblTables WHERE IdTable=7 FOR JSON PATH,INCLUDE_NULL_VALUES) TableNT02,
 (SELECT * FROM dbo.tblOrder_detail WHERE IdOrder IN(4043,4055,4057) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Details,
 (SELECT * FROM dbo.tblMomoPayment WHERE IdOrder IN(4043,4055,4057) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Momo,
 (SELECT * FROM dbo.tblOrderPayment WHERE IdOrder IN(4043,4055,4057) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Ledger,
 (SELECT * FROM dbo.tblVnpayPayment WHERE IdOrder IN(4043,4055,4057) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Vnpay,
 (SELECT e.* FROM dbo.tblVnpayIpnEvent e JOIN dbo.tblVnpayPayment v ON v.Id=e.VnpayPaymentId WHERE v.IdOrder IN(4043,4055,4057) ORDER BY e.Id FOR JSON PATH,INCLUDE_NULL_VALUES) VnpayAudit,
 (SELECT * FROM dbo.tblOrderPaymentAdjustment WHERE IdOrder IN(4043,4055,4057) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Adjustment,
 (SELECT * FROM dbo.tblVnpayRefund WHERE IdOrder IN(4043,4055,4057) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Refund,
 (SELECT a.* FROM dbo.tblVnpayRefundAudit a JOIN dbo.tblVnpayRefund r ON r.Id=a.RefundId WHERE r.IdOrder IN(4043,4055,4057) ORDER BY a.Id FOR JSON PATH,INCLUDE_NULL_VALUES) RefundAudit,
 (SELECT * FROM dbo.tblOrderPromotion WHERE IdOrder IN(4043,4055,4057) ORDER BY IdOrder FOR JSON PATH,INCLUDE_NULL_VALUES) Promotion,
 (SELECT * FROM dbo.tblPromotionUsage WHERE IdOrder IN(4043,4055,4057) ORDER BY IdOrder,IdPromotion FOR JSON PATH,INCLUDE_NULL_VALUES) Usage,
 (SELECT * FROM dbo.tblPointHistory WHERE ReferenceId IN(4043,4055,4057) ORDER BY IdHistory FOR JSON PATH,INCLUDE_NULL_VALUES) Points,
 (SELECT * FROM dbo.tblMembershipCard WHERE IdCustomer IN(SELECT IdCustomer FROM dbo.tblOrder WHERE IdOrder IN(4043,4055,4057)) ORDER BY IdCard FOR JSON PATH,INCLUDE_NULL_VALUES) Cards,
 (SELECT * FROM dbo.BookingCancellation WHERE BookingId IN(4067,4069) ORDER BY BookingId FOR JSON PATH,INCLUDE_NULL_VALUES) OtherBookingAudit,
 (SELECT * FROM dbo.tblOrder_cancelled WHERE IdOrder IN(4055,4057) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) OtherOrderAudit,
 (SELECT * FROM dbo.tblBookingConfirmation WHERE BookingId IN(4053,4067,4069) ORDER BY BookingId FOR JSON PATH,INCLUDE_NULL_VALUES) Confirmation,
 (SELECT * FROM dbo.tblBookingEmailOutbox WHERE BookingId IN(4053,4067,4069) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Outbox,
 (SELECT IdOrder,IdBooking,IdCustomer,IdTable,IdUser,OrderDate,TimeIn,TimeOut,TotalAmount,OriginalAmount,TotalCost,RedeemAmount,PointsRedeemed,PointsEarned,PaymentMethod,PaymentTime,Status,IsPristineDraft,Notes FROM dbo.tblOrder WHERE IdOrder=4043 FOR JSON PATH,INCLUDE_NULL_VALUES) FinancialHeader,
 (SELECT IdBooking,IdCustomer,IdBranch,IdTable,Email,BookingDate,TimeSlot,NumberGuests,PrePayment,Note,ServiceStartedAtUtc,ServiceEndedAtUtc,FinishedByUserId FROM dbo.tblBooking WHERE IdBooking=4053 FOR JSON PATH,INCLUDE_NULL_VALUES) BookingFacts
 FOR JSON PATH,INCLUDE_NULL_VALUES));';
BEGIN TRY
 SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
 BEGIN TRANSACTION;
 IF EXISTS(SELECT 1 FROM sys.triggers WHERE is_disabled=0 AND parent_id IN
   (OBJECT_ID(N'dbo.tblOrder'),OBJECT_ID(N'dbo.tblBooking'),OBJECT_ID(N'dbo.BookingCancellation'),OBJECT_ID(N'dbo.tblOrder_cancelled')))
   THROW 51002,'Unexpected writer trigger.',1;
 IF NOT EXISTS(SELECT 1 FROM dbo.tblUser u JOIN dbo.tblRole r ON r.IdRole=u.IdRole WHERE u.IdUser=@Actor AND u.IsActive=1 AND r.RoleName=N'Admin')
   THROW 51003,'Approved actor unavailable.',1;
 SELECT IdBooking AS LockedBooking FROM dbo.tblBooking WITH(UPDLOCK,HOLDLOCK) WHERE IdBooking=4053;
 SELECT IdOrder AS LockedOrder FROM dbo.tblOrder WITH(UPDLOCK,HOLDLOCK) WHERE IdBooking=4053 ORDER BY IdOrder;
 SELECT Id AS LockedMomo FROM dbo.tblMomoPayment WITH(UPDLOCK,HOLDLOCK) WHERE IdOrder=4043;
 IF (SELECT COUNT(*) FROM dbo.tblOrder WHERE IdBooking=4053)<>1
 OR NOT EXISTS(SELECT 1 FROM dbo.tblOrder o JOIN dbo.tblBooking b ON b.IdBooking=o.IdBooking
   JOIN dbo.tblMomoPayment p ON p.IdOrder=o.IdOrder
   WHERE o.IdOrder=4043 AND b.IdBooking=4053 AND b.IdBranch=2 AND o.IdCustomer=2032 AND b.IdCustomer=o.IdCustomer
    AND o.IdTable IS NULL AND b.IdTable IS NULL AND b.isActive=1 AND b.IdStatus=1
    AND b.ServiceStartedAtUtc IS NULL AND b.ServiceEndedAtUtc IS NULL AND b.FinishedByUserId IS NULL
    AND COALESCE(b.PrePayment,0)=0 AND o.Status=1 AND o.IsPristineDraft=0
    AND o.TotalAmount=535000 AND o.OriginalAmount=640000 AND o.TotalCost IS NULL AND o.PaymentTime IS NULL
    AND o.TimeIn IS NULL AND o.TimeOut IS NULL AND COALESCE(o.RedeemAmount,0)=0
    AND COALESCE(o.PointsRedeemed,0)=0 AND COALESCE(o.PointsEarned,0)=0
    AND o.VoidedAtUtc IS NULL AND o.VoidedByUserId IS NULL AND o.VoidReason IS NULL
    AND p.Id=2 AND p.PartnerCode=N'MOMO' AND p.State=0 AND p.Amount=481500 AND p.OrderTotal=535000
    AND p.RedeemAmount=0 AND p.RedeemPoints=0 AND p.PaymentMethod=o.PaymentMethod
    AND p.TransId IS NULL AND p.ResultCode IS NULL AND p.CompletedAt IS NULL)
   THROW 51004,'Exact demo baseline changed.',1;
 IF (SELECT COUNT(*) FROM dbo.tblMomoPayment WHERE IdOrder=4043)<>1
   OR EXISTS(SELECT 1 FROM dbo.tblOrderPayment WITH(UPDLOCK,HOLDLOCK) WHERE IdOrder=4043)
   OR EXISTS(SELECT 1 FROM dbo.tblVnpayPayment WITH(UPDLOCK,HOLDLOCK) WHERE IdOrder=4043)
   OR EXISTS(SELECT 1 FROM dbo.tblPointHistory WITH(UPDLOCK,HOLDLOCK) WHERE ReferenceId=4043)
   OR EXISTS(SELECT 1 FROM dbo.tblPromotionUsage WITH(UPDLOCK,HOLDLOCK) WHERE IdOrder=4043)
   OR EXISTS(SELECT 1 FROM dbo.tblBookingRefundRequest WHERE BookingId=4053 OR MomoPaymentId=2)
   OR EXISTS(SELECT 1 FROM dbo.BookingCancellation WHERE BookingId=4053)
   OR EXISTS(SELECT 1 FROM dbo.tblOrder_cancelled WHERE IdOrder=4043)
   THROW 51005,'Unexpected receipt/points/usage/refund/audit history.',1;
 IF OBJECT_ID(N'dbo.tblPaymentTender',N'U') IS NOT NULL
   EXEC(N'IF EXISTS(SELECT 1 FROM dbo.tblPaymentTender WITH(UPDLOCK,HOLDLOCK) WHERE IdOrder=4043) THROW 51006,''Unexpected Tender'',1;');
 IF (SELECT COUNT(*) FROM dbo.tblOrder_detail WHERE IdOrder=4043)<>2
   OR NOT EXISTS(SELECT 1 FROM dbo.tblOrder_detail WHERE Id=4058 AND IdOrder=4043 AND Quantity=1 AND PriceSale=175000 AND OriginalPrice=190000 AND Amount=175000)
   OR NOT EXISTS(SELECT 1 FROM dbo.tblOrder_detail WHERE Id=4059 AND IdOrder=4043 AND Quantity=3 AND PriceSale=120000 AND OriginalPrice=150000 AND Amount=360000)
   OR NOT EXISTS(SELECT 1 FROM dbo.tblOrderPromotion WHERE IdOrder=4043 AND IdPromotion=1 AND EligibleAmount=535000 AND DiscountAmount=53500 AND ConfirmedAtUtc IS NOT NULL)
   THROW 51007,'Money or promotion snapshots changed.',1;
 EXEC sys.sp_executesql @ProtectedSql,N'@Digest varbinary(32) OUTPUT',@Digest=@Before OUTPUT;
 UPDATE dbo.tblOrder SET VoidedAtUtc=@Now,VoidedByUserId=@Actor,VoidReason=@Reason
   WHERE IdOrder=4043 AND IdBooking=4053 AND VoidedAtUtc IS NULL;
 IF @@ROWCOUNT<>1 THROW 51008,'Wrong Order update count.',1;
 UPDATE dbo.tblBooking SET isActive=0,IdStatus=3 WHERE IdBooking=4053 AND isActive=1 AND IdStatus=1;
 IF @@ROWCOUNT<>1 THROW 51009,'Wrong Booking update count.',1;
 INSERT dbo.BookingCancellation(BookingId,CancelledByUserId,CancelledAtUtc,Reason) VALUES(4053,@Actor,@Now,@Reason);
 INSERT dbo.tblOrder_cancelled(IdOrder,CancelledBy,Description,CancellDate)
   VALUES(4043,@Actor,@Reason,CONVERT(datetime,DATEADD(hour,7,@Now)));
 EXEC sys.sp_executesql @ProtectedSql,N'@Digest varbinary(32) OUTPUT',@Digest=@After OUTPUT;
 IF @Before IS NULL OR @After IS NULL OR @Before<>@After THROW 51010,'Protected data changed; rollback.',1;
 IF NOT EXISTS(SELECT 1 FROM dbo.tblOrder o JOIN dbo.tblBooking b ON b.IdBooking=o.IdBooking
   JOIN dbo.BookingCancellation a ON a.BookingId=b.IdBooking
   JOIN dbo.tblOrder_cancelled h ON h.IdOrder=o.IdOrder
   WHERE o.IdOrder=4043 AND b.IdBooking=4053 AND o.VoidedAtUtc=@Now AND o.VoidedByUserId=@Actor AND o.VoidReason=@Reason
    AND b.isActive=0 AND b.IdStatus=3 AND o.PaymentTime IS NULL AND o.TotalCost IS NULL
    AND a.CancelledByUserId=@Actor AND a.CancelledAtUtc=@Now AND a.Reason=@Reason
    AND h.CancelledBy=@Actor AND h.Description=@Reason)
   THROW 51011,'Audit/lifecycle postcondition failed.',1;
 COMMIT TRANSACTION;
 SELECT 'COMMITTED' AS Result,4043 AS OrderId,4053 AS BookingId,@Now AS VoidedAtUtc,
   CONVERT(varchar(64),@After,2) AS ProtectedDataHash;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
