-- Owner-approved one-time closure. Does NOT assert payment failed or release provider funds.
-- Order 4043 / Booking 4053 is deliberately excluded: historical MoMo Sandbox unproven.
-- Requires the narrow Development financial-classifier exception in source.
-- No email enqueue, payment mutation, schema/config/history migration changes.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 10000;
IF @@TRANCOUNT<>0 OR DB_NAME()<>N'KD_Restaurant'
 OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS'
 OR CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))<>N'ONLINE'
 THROW 51000,'Wrong target, offline or existing transaction.',1;

-- This unique backup was created COPY_ONLY WITH CHECKSUM immediately before this operation.
DECLARE @Backup nvarchar(4000)=N'C:\Program Files\Microsoft SQL Server\MSSQL16.SQLEXPRESS\MSSQL\Backup\KD_Restaurant_Pre_VoidSandbox4055_4057_20261202_111627613_AC565ED9B1B54BE39A638C3C9C0AD697.bak';
IF NOT EXISTS(SELECT 1 FROM msdb.dbo.backupset b JOIN msdb.dbo.backupmediafamily f
 ON f.media_set_id=b.media_set_id WHERE f.physical_device_name=@Backup
 AND b.database_name=N'KD_Restaurant' AND b.type='D' AND b.is_copy_only=1
 AND b.has_backup_checksums=1 AND b.backup_finish_date>=DATEADD(hour,-1,GETDATE()))
 THROW 51001,'Required recent checked COPY_ONLY backup missing.',1;
RESTORE VERIFYONLY FROM DISK=@Backup WITH CHECKSUM;

DECLARE @Scope TABLE(OrderId int PRIMARY KEY,BookingId int UNIQUE,BranchId int,
 Amount int,ReceiptId uniqueidentifier,ProviderId uniqueidentifier);
INSERT @Scope VALUES
 (4055,4067,2,600000,'5970f713-7a93-4290-8307-8d21bc95e443','dbdca1b8-02b8-4a23-9ba9-50dc330999e7'),
 (4057,4069,1,444000,'1e6cdf51-53b5-444d-a3b1-d36230d8c0ef','7bcb2f58-73a1-4235-8344-5ef61efd0448');
DECLARE @Now datetime2(7)=SYSUTCDATETIME(),@Actor int=11;
DECLARE @Reason nvarchar(255)=N'[Demo Sandbox đóng riêng] Theo phê duyệt chủ dự án; giữ nguyên Pending, chưa kết luận kết quả thanh toán.';
DECLARE @Before varbinary(32),@After varbinary(32);
-- Used twice on this same connection/transaction; output only hashes, never payloads.
DECLARE @ProtectedSql nvarchar(max)=N'SELECT @Digest=HASHBYTES(''SHA2_256'',(SELECT
 (SELECT * FROM dbo.tblOrder WHERE IdOrder=4043 FOR JSON PATH,INCLUDE_NULL_VALUES) ProtectedMomoOrder,
 (SELECT * FROM dbo.tblBooking WHERE IdBooking IN(4053,4066) ORDER BY IdBooking FOR JSON PATH,INCLUDE_NULL_VALUES) ProtectedBookings,
 (SELECT * FROM dbo.tblOrder WHERE IdBooking=4066 ORDER BY IdOrder FOR JSON PATH,INCLUDE_NULL_VALUES) ProtectedBookingOrders,
 (SELECT * FROM dbo.tblOrder_detail WHERE IdOrder IN(4055,4057,4043) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Details,
 (SELECT * FROM dbo.tblMomoPayment WHERE IdOrder IN(4055,4057,4043) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Momo,
 (SELECT * FROM dbo.tblOrderPayment WHERE IdOrder IN(4055,4057,4043) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Ledger,
 (SELECT * FROM dbo.tblOrderPaymentAdjustment WHERE IdOrder IN(4055,4057,4043) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Adjustments,
 (SELECT * FROM dbo.tblVnpayPayment WHERE IdOrder IN(4055,4057,4043) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Vnpay,
 (SELECT e.* FROM dbo.tblVnpayIpnEvent e JOIN dbo.tblVnpayPayment p ON p.Id=e.VnpayPaymentId WHERE p.IdOrder IN(4055,4057,4043) ORDER BY e.Id FOR JSON PATH,INCLUDE_NULL_VALUES) ProviderAudit,
 (SELECT * FROM dbo.tblVnpayRefund WHERE IdOrder IN(4055,4057,4043) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Refunds,
 (SELECT a.* FROM dbo.tblVnpayRefundAudit a JOIN dbo.tblVnpayRefund r ON r.Id=a.RefundId WHERE r.IdOrder IN(4055,4057,4043) ORDER BY a.Id FOR JSON PATH,INCLUDE_NULL_VALUES) RefundAudit,
 (SELECT * FROM dbo.tblPointHistory WHERE ReferenceId IN(4055,4057,4043) ORDER BY IdHistory FOR JSON PATH,INCLUDE_NULL_VALUES) Points,
 (SELECT * FROM dbo.tblMembershipCard WHERE IdCustomer IN(SELECT IdCustomer FROM dbo.tblOrder WHERE IdOrder IN(4055,4057,4043)) ORDER BY IdCard FOR JSON PATH,INCLUDE_NULL_VALUES) Cards,
 (SELECT * FROM dbo.tblOrderPromotion WHERE IdOrder IN(4055,4057,4043) ORDER BY IdOrder FOR JSON PATH,INCLUDE_NULL_VALUES) Promotions,
 (SELECT * FROM dbo.tblPromotionUsage WHERE IdOrder IN(4055,4057,4043) ORDER BY IdOrder,IdPromotion FOR JSON PATH,INCLUDE_NULL_VALUES) Usage,
 (SELECT * FROM dbo.tblBookingConfirmation WHERE BookingId IN(4067,4069,4053) ORDER BY BookingId FOR JSON PATH,INCLUDE_NULL_VALUES) Confirmation,
 (SELECT * FROM dbo.tblBookingEmailOutbox WHERE BookingId IN(4067,4069,4053) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES) Outbox,
 (SELECT IdOrder,IdBooking,IdCustomer,IdTable,IdUser,OrderDate,TimeIn,TimeOut,TotalAmount,OriginalAmount,TotalCost,RedeemAmount,PointsRedeemed,PointsEarned,PaymentMethod,PaymentTime,Status,IsPristineDraft,Notes FROM dbo.tblOrder WHERE IdOrder IN(4055,4057) ORDER BY IdOrder FOR JSON PATH,INCLUDE_NULL_VALUES) FinancialHeaders
 FOR JSON PATH,INCLUDE_NULL_VALUES));';
BEGIN TRY
 SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
 BEGIN TRANSACTION;
 IF EXISTS(SELECT 1 FROM sys.triggers WHERE is_disabled=0 AND parent_id IN
   (OBJECT_ID(N'dbo.tblOrder'),OBJECT_ID(N'dbo.tblBooking'),OBJECT_ID(N'dbo.tblTables'),
    OBJECT_ID(N'dbo.BookingCancellation'),OBJECT_ID(N'dbo.tblOrder_cancelled')))
   THROW 51002,'Unexpected writer trigger; stop.',1;
 IF NOT EXISTS(SELECT 1 FROM dbo.tblUser u JOIN dbo.tblRole r ON r.IdRole=u.IdRole
   WHERE u.IdUser=@Actor AND u.IsActive=1 AND r.RoleName=N'Admin')
   THROW 51003,'Approved Super Admin actor unavailable.',1;
 SELECT b.IdBooking AS LockedBooking FROM dbo.tblBooking b WITH(UPDLOCK,HOLDLOCK)
   JOIN @Scope s ON s.BookingId=b.IdBooking ORDER BY b.IdBooking;
 SELECT o.IdOrder AS LockedOrder FROM dbo.tblOrder o WITH(UPDLOCK,HOLDLOCK)
   JOIN @Scope s ON s.OrderId=o.IdOrder AND s.BookingId=o.IdBooking ORDER BY o.IdOrder;
 SELECT p.Id AS LockedReceipt FROM dbo.tblOrderPayment p WITH(UPDLOCK,HOLDLOCK)
   JOIN @Scope s ON s.OrderId=p.IdOrder ORDER BY p.Id;
 SELECT v.Id AS LockedAttempt FROM dbo.tblVnpayPayment v WITH(UPDLOCK,HOLDLOCK)
   JOIN @Scope s ON s.OrderId=v.IdOrder ORDER BY v.Id;
 SELECT IdTable AS LockedTable FROM dbo.tblTables WITH(UPDLOCK,HOLDLOCK) WHERE IdTable=7;
 IF (SELECT COUNT(*) FROM dbo.tblOrder o JOIN @Scope s ON s.OrderId=o.IdOrder AND s.BookingId=o.IdBooking
   JOIN dbo.tblBooking b ON b.IdBooking=s.BookingId
   WHERE o.IdCustomer=b.IdCustomer AND b.IdBranch=s.BranchId AND b.isActive=1
    AND o.Status=1 AND o.TotalAmount=s.Amount AND o.PaymentTime IS NULL AND o.TotalCost IS NULL
    AND o.TimeOut IS NULL AND o.VoidedAtUtc IS NULL AND o.VoidedByUserId IS NULL AND o.VoidReason IS NULL
    AND o.IsPristineDraft=0 AND COALESCE(o.RedeemAmount,0)=0 AND COALESCE(o.PointsRedeemed,0)=0
    AND COALESCE(o.PointsEarned,0)=0 AND COALESCE(b.PrePayment,0)=0
    AND b.ServiceEndedAtUtc IS NULL AND b.FinishedByUserId IS NULL
    AND ((o.IdOrder=4055 AND b.IdStatus=2 AND b.IdTable=7 AND o.IdTable=7 AND b.ServiceStartedAtUtc<=@Now AND o.TimeIn IS NOT NULL)
      OR(o.IdOrder=4057 AND b.IdStatus=1 AND b.IdTable IS NULL AND o.IdTable IS NULL AND b.ServiceStartedAtUtc IS NULL AND o.TimeIn IS NULL)))<>2
   THROW 51004,'Order/Booking baseline changed.',1;
 IF EXISTS(SELECT 1 FROM dbo.tblOrder o JOIN @Scope s ON s.BookingId=o.IdBooking WHERE o.IdOrder<>s.OrderId)
   THROW 51005,'Booking contains other Order.',1;
 IF EXISTS(SELECT 1 FROM @Scope s WHERE
   (SELECT COUNT(*) FROM dbo.tblOrder_detail d WHERE d.IdOrder=s.OrderId)<>1 OR
   (SELECT SUM(CONVERT(bigint,d.Amount)) FROM dbo.tblOrder_detail d WHERE d.IdOrder=s.OrderId)<>s.Amount)
   THROW 51006,'Unexpected detail count/total.',1;
 IF EXISTS(SELECT 1 FROM dbo.tblOrder_detail d JOIN @Scope s ON s.OrderId=d.IdOrder
   WHERE d.Quantity IS NULL OR d.Quantity<=0 OR d.PriceSale IS NULL OR d.OriginalPrice IS NULL
    OR CONVERT(bigint,d.Quantity)*d.PriceSale<>d.Amount OR d.Amount<0)
   OR EXISTS(SELECT 1 FROM dbo.tblOrder o JOIN @Scope s ON s.OrderId=o.IdOrder
    WHERE o.OriginalAmount IS NULL OR o.OriginalAmount<>(SELECT SUM(CONVERT(bigint,d.Quantity)*d.OriginalPrice) FROM dbo.tblOrder_detail d WHERE d.IdOrder=o.IdOrder))
   THROW 51007,'Invalid immutable money snapshot.',1;
 IF (SELECT COUNT(*) FROM dbo.tblOrderPayment p JOIN @Scope s ON s.ReceiptId=p.Id AND s.OrderId=p.IdOrder
   JOIN dbo.tblVnpayPayment v ON v.Id=s.ProviderId AND v.OrderPaymentId=p.Id AND v.IdOrder=p.IdOrder
   WHERE p.Status=0 AND p.PaymentProvider=1 AND p.PaymentMethod=2 AND p.Amount=s.Amount
    AND p.Currency='VND' AND p.GoodsSnapshot=s.Amount AND p.PayableSnapshot=s.Amount
    AND p.PromotionSnapshot=0 AND p.RedeemSnapshot=0 AND p.PointsSnapshot=0
    AND p.ConfirmedAtUtc IS NULL AND p.IsDisputed=0 AND p.RefundedAtUtc IS NULL
    AND p.ReconciledAtUtc IS NULL AND p.ClosedAtUtc IS NULL AND p.ActorId>0
    AND v.State=1 AND v.Environment=N'Sandbox' AND v.Amount=s.Amount AND v.Currency=p.Currency
    AND v.CustomerUserId=p.ActorId AND v.CreatedAtUtc=p.CreatedAtUtc AND v.ExpiresAtUtc>v.CreatedAtUtc
    AND LEN(v.TxnRef)=32 AND LEN(v.TmnCode)=8 AND v.TransactionNo IS NULL AND v.ResponseCode IS NULL
    AND v.TransactionStatus IS NULL AND v.ConfirmedAtUtc IS NULL AND v.IpnReceivedAtUtc IS NULL AND v.ReviewReason IS NULL)<>2
   THROW 51008,'Exact Sandbox pending evidence no longer matches.',1;
 IF (SELECT COUNT(*) FROM dbo.tblOrderPayment WHERE IdOrder IN(4055,4057))<>2
   OR (SELECT COUNT(*) FROM dbo.tblVnpayPayment WHERE IdOrder IN(4055,4057))<>2
   OR EXISTS(SELECT 1 FROM dbo.tblMomoPayment WHERE IdOrder IN(4055,4057))
   OR EXISTS(SELECT 1 FROM dbo.tblVnpayRefund WHERE IdOrder IN(4055,4057))
   OR EXISTS(SELECT 1 FROM dbo.tblPointHistory WHERE ReferenceId IN(4055,4057))
   OR EXISTS(SELECT 1 FROM dbo.tblOrderPromotion WHERE IdOrder IN(4055,4057))
   OR EXISTS(SELECT 1 FROM dbo.tblPromotionUsage WHERE IdOrder IN(4055,4057))
   OR EXISTS(SELECT 1 FROM dbo.BookingCancellation WHERE BookingId IN(4067,4069))
   OR EXISTS(SELECT 1 FROM dbo.tblOrder_cancelled WHERE IdOrder IN(4055,4057))
   THROW 51009,'Unexpected payment/points/promotion/audit history.',1;
 IF NOT EXISTS(SELECT 1 FROM dbo.tblTables t JOIN dbo.tblArea a ON a.IdArea=t.IdArea
   WHERE t.IdTable=7 AND t.TableName=N'NT-02' AND t.IdStatus=3 AND t.isActive=1 AND a.IdBranch=2)
   OR NOT EXISTS(SELECT 1 FROM dbo.tblTable_status WHERE IdStatus=1 AND isActive=1)
   OR EXISTS(SELECT 1 FROM dbo.tblBooking WITH(UPDLOCK,HOLDLOCK)
      WHERE IdTable=7 AND isActive=1 AND ServiceEndedAtUtc IS NULL AND IdBooking<>4067)
   THROW 51010,'Cannot release NT-02 without affecting another Booking.',1;
 EXEC sys.sp_executesql @ProtectedSql,N'@Digest varbinary(32) OUTPUT',@Digest=@Before OUTPUT;

 SELECT o.IdOrder,b.IdBooking,b.IdStatus AS BookingStatus,t.TableName,t.IdStatus AS TableStatus,o.VoidedAtUtc AS BeforeVoidedAtUtc
   FROM dbo.tblOrder o JOIN @Scope s ON s.OrderId=o.IdOrder JOIN dbo.tblBooking b ON b.IdBooking=s.BookingId
   LEFT JOIN dbo.tblTables t ON t.IdTable=b.IdTable;
 UPDATE o SET VoidedAtUtc=@Now,VoidedByUserId=@Actor,VoidReason=@Reason
   FROM dbo.tblOrder o JOIN @Scope s ON s.OrderId=o.IdOrder AND s.BookingId=o.IdBooking;
 IF @@ROWCOUNT<>2 THROW 51011,'Wrong number of Order updates.',1;
 UPDATE b SET isActive=0,IdStatus=3,
   ServiceEndedAtUtc=CASE WHEN b.ServiceStartedAtUtc IS NOT NULL THEN @Now ELSE NULL END,
   FinishedByUserId=CASE WHEN b.ServiceStartedAtUtc IS NOT NULL THEN @Actor ELSE NULL END
   FROM dbo.tblBooking b JOIN @Scope s ON s.BookingId=b.IdBooking;
 IF @@ROWCOUNT<>2 THROW 51012,'Wrong number of Booking updates.',1;
 INSERT dbo.BookingCancellation(BookingId,CancelledByUserId,CancelledAtUtc,Reason)
   SELECT BookingId,@Actor,@Now,@Reason FROM @Scope;
 IF @@ROWCOUNT<>2 THROW 51013,'Wrong Booking audit count.',1;
 INSERT dbo.tblOrder_cancelled(IdOrder,CancelledBy,Description,CancellDate)
   SELECT OrderId,@Actor,@Reason,CONVERT(datetime,DATEADD(hour,7,@Now)) FROM @Scope;
 IF @@ROWCOUNT<>2 THROW 51014,'Wrong Order audit count.',1;
 UPDATE dbo.tblTables SET IdStatus=1 WHERE IdTable=7 AND TableName=N'NT-02' AND IdStatus=3;
 IF @@ROWCOUNT<>1 THROW 51015,'Wrong table update count.',1;

 EXEC sys.sp_executesql @ProtectedSql,N'@Digest varbinary(32) OUTPUT',@Digest=@After OUTPUT;
 IF @Before IS NULL OR @After IS NULL OR @Before<>@After
   THROW 51016,'Protected payments/details/points/promotion/other bookings changed; rollback.',1;
 IF (SELECT COUNT(*) FROM dbo.tblOrder o JOIN @Scope s ON s.OrderId=o.IdOrder
   JOIN dbo.tblBooking b ON b.IdBooking=s.BookingId
   JOIN dbo.BookingCancellation c ON c.BookingId=b.IdBooking
   WHERE o.VoidedAtUtc=@Now AND o.VoidedByUserId=@Actor AND o.VoidReason=@Reason
    AND b.isActive=0 AND b.IdStatus=3 AND c.CancelledByUserId=@Actor AND c.CancelledAtUtc=@Now AND c.Reason=@Reason
    AND ((s.OrderId=4055 AND b.ServiceEndedAtUtc=@Now AND b.FinishedByUserId=@Actor)
      OR(s.OrderId=4057 AND b.ServiceEndedAtUtc IS NULL AND b.FinishedByUserId IS NULL)))<>2
   THROW 51017,'Post-write audit/lifecycle mismatch.',1;
 IF NOT EXISTS(SELECT 1 FROM dbo.tblTables WHERE IdTable=7 AND IdStatus=1)
   THROW 51018,'NT-02 not released.',1;
 COMMIT TRANSACTION;
 SELECT 'COMMITTED' AS Result,CONVERT(varchar(64),@After,2) AS ProtectedDataHash,@Now AS ClosedAtUtc;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
