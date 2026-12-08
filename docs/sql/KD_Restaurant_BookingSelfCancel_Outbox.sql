-- Approved three-table deployment. Requires fresh full COPY_ONLY/CHECKSUM backup,
-- RESTORE VERIFYONLY WITH CHECKSUM, exact target and review of this entire file.
-- No existing tables altered; no backfill, data seeding or migration history writes.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 15000;
IF ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),N'') COLLATE Latin1_General_100_BIN2<>N'KHACDUC204\SQLEXPRESS'
 OR DB_NAME() COLLATE Latin1_General_100_BIN2<>N'KD_Restaurant' OR DATABASEPROPERTYEX(DB_NAME(),'Status')<>N'ONLINE'
 OR DATABASEPROPERTYEX(DB_NAME(),'Updateability')<>N'READ_WRITE' OR @@TRANCOUNT<>0
 THROW 51700,N'Wrong target or state.',1;
DECLARE @proof nvarchar(max)=N'SELECT @result=(SELECT
 CONVERT(varchar(64),HASHBYTES(''SHA2_256'',(SELECT * FROM dbo.tblBooking ORDER BY IdBooking FOR JSON PATH,INCLUDE_NULL_VALUES)),2) BookingHash,
 CONVERT(varchar(64),HASHBYTES(''SHA2_256'',(SELECT * FROM dbo.tblOrder ORDER BY IdOrder FOR JSON PATH,INCLUDE_NULL_VALUES)),2) OrderHash,
 CONVERT(varchar(64),HASHBYTES(''SHA2_256'',(SELECT * FROM dbo.tblOrder_detail ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2) DetailHash,
 CONVERT(varchar(64),HASHBYTES(''SHA2_256'',(SELECT * FROM dbo.tblMomoPayment ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2) PaymentHash,
 CONVERT(varchar(64),HASHBYTES(''SHA2_256'',(SELECT * FROM dbo.tblTables ORDER BY IdTable FOR JSON PATH,INCLUDE_NULL_VALUES)),2) TableHash,
 CONVERT(varchar(64),HASHBYTES(''SHA2_256'',(SELECT * FROM dbo.__EFMigrationsHistory ORDER BY MigrationId FOR JSON PATH,INCLUDE_NULL_VALUES)),2) HistoryHash
 FOR JSON PATH,WITHOUT_ARRAY_WRAPPER);';
DECLARE @before nvarchar(max),@after nvarchar(max),@n bigint,@cutoff int;
BEGIN TRY
 BEGIN TRANSACTION;
 IF EXISTS(SELECT 1 FROM sys.objects WHERE name IN(N'tblBookingConfirmation',N'tblBookingRefundRequest',N'tblBookingEmailOutbox'))
  OR EXISTS(SELECT 1 FROM sys.triggers WHERE parent_class=0 AND is_disabled=0)
  THROW 51701,N'Objects already exist or enabled DDL trigger; stop without replay.',1;
 IF (SELECT COUNT(*) FROM sys.columns WHERE
  (object_id=OBJECT_ID(N'dbo.tblBooking') AND name=N'IdBooking' AND system_type_id=56 AND is_nullable=0) OR
  (object_id=OBJECT_ID(N'dbo.tblTables') AND name=N'IdTable' AND system_type_id=56 AND is_nullable=0) OR
  (object_id=OBJECT_ID(N'dbo.tblUser') AND name=N'IdUser' AND system_type_id=56 AND is_nullable=0) OR
  (object_id=OBJECT_ID(N'dbo.tblMomoPayment') AND name=N'Id' AND system_type_id=127 AND is_nullable=0))<>4
  THROW 51702,N'Referenced key types differ.',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE is_primary_key=1 AND object_id IN(OBJECT_ID(N'dbo.tblBooking'),OBJECT_ID(N'dbo.tblTables'),OBJECT_ID(N'dbo.tblUser'),OBJECT_ID(N'dbo.tblMomoPayment')))<>4
  THROW 51703,N'Referenced primary keys missing.',1;
 SELECT @n=COUNT_BIG(*) FROM dbo.tblBooking WITH(TABLOCK,HOLDLOCK);
 SELECT @cutoff=ISNULL(MAX(IdBooking),0) FROM dbo.tblBooking;
 SELECT @n=COUNT_BIG(*) FROM dbo.tblOrder WITH(TABLOCK,HOLDLOCK);
 SELECT @n=COUNT_BIG(*) FROM dbo.tblOrder_detail WITH(TABLOCK,HOLDLOCK);
 SELECT @n=COUNT_BIG(*) FROM dbo.tblMomoPayment WITH(TABLOCK,HOLDLOCK);
 SELECT @n=COUNT_BIG(*) FROM dbo.tblTables WITH(TABLOCK,HOLDLOCK);
 SELECT @n=COUNT_BIG(*) FROM dbo.__EFMigrationsHistory WITH(TABLOCK,HOLDLOCK);
 EXEC sys.sp_executesql @proof,N'@result nvarchar(max) OUTPUT',@before OUTPUT;

 CREATE TABLE dbo.tblBookingConfirmation(
  BookingId int NOT NULL CONSTRAINT PK_tblBookingConfirmation PRIMARY KEY,
  FirstTableId int NOT NULL,ConfirmedByUserId int NOT NULL,ConfirmedAtUtc datetime2(7) NOT NULL,
  CONSTRAINT FK_tblBookingConfirmation_Booking FOREIGN KEY(BookingId) REFERENCES dbo.tblBooking(IdBooking) ON DELETE NO ACTION,
  CONSTRAINT FK_tblBookingConfirmation_Table FOREIGN KEY(FirstTableId) REFERENCES dbo.tblTables(IdTable) ON DELETE NO ACTION,
  CONSTRAINT FK_tblBookingConfirmation_User FOREIGN KEY(ConfirmedByUserId) REFERENCES dbo.tblUser(IdUser) ON DELETE NO ACTION);
 CREATE INDEX IX_tblBookingConfirmation_Actor_Time ON dbo.tblBookingConfirmation(ConfirmedByUserId,ConfirmedAtUtc);
 CREATE INDEX IX_tblBookingConfirmation_Table ON dbo.tblBookingConfirmation(FirstTableId);

 CREATE TABLE dbo.tblBookingRefundRequest(
  Id uniqueidentifier NOT NULL CONSTRAINT PK_tblBookingRefundRequest PRIMARY KEY,
  BookingId int NOT NULL,MomoPaymentId bigint NOT NULL,RequestedAmount bigint NOT NULL,CapturedAmountSnapshot bigint NOT NULL,
  RequestedAtUtc datetime2(7) NOT NULL,RequestedByUserId int NULL,RequestSource tinyint NOT NULL,GuestGrantFingerprint binary(32) NULL,
  Status tinyint NOT NULL,ProcessedAtUtc datetime2(7) NULL,ProcessedByUserId int NULL,Note nvarchar(500) NULL,RowVersion rowversion NOT NULL,
  CONSTRAINT UQ_tblBookingRefundRequest_Payment UNIQUE(MomoPaymentId),
  CONSTRAINT FK_tblBookingRefundRequest_Booking FOREIGN KEY(BookingId) REFERENCES dbo.tblBooking(IdBooking) ON DELETE NO ACTION,
  CONSTRAINT FK_tblBookingRefundRequest_Payment FOREIGN KEY(MomoPaymentId) REFERENCES dbo.tblMomoPayment(Id) ON DELETE NO ACTION,
  CONSTRAINT FK_tblBookingRefundRequest_Requester FOREIGN KEY(RequestedByUserId) REFERENCES dbo.tblUser(IdUser) ON DELETE NO ACTION,
  CONSTRAINT FK_tblBookingRefundRequest_Processor FOREIGN KEY(ProcessedByUserId) REFERENCES dbo.tblUser(IdUser) ON DELETE NO ACTION,
  CONSTRAINT CK_tblBookingRefundRequest_Amount CHECK(RequestedAmount>0 AND CapturedAmountSnapshot>0 AND RequestedAmount<=CapturedAmountSnapshot),
  CONSTRAINT CK_tblBookingRefundRequest_Source CHECK(RequestSource IN(1,3) AND GuestGrantFingerprint IS NULL AND ((RequestSource=1 AND RequestedByUserId IS NOT NULL) OR (RequestSource=3 AND RequestedByUserId IS NULL))),
  CONSTRAINT CK_tblBookingRefundRequest_Status CHECK(Status IN(0,1,2)),
  CONSTRAINT CK_tblBookingRefundRequest_Processing CHECK((Status=0 AND ProcessedAtUtc IS NULL AND ProcessedByUserId IS NULL) OR (Status IN(1,2) AND ProcessedAtUtc IS NOT NULL AND ProcessedByUserId IS NOT NULL AND ProcessedAtUtc>=RequestedAtUtc)));
 CREATE INDEX IX_tblBookingRefundRequest_Booking_Time ON dbo.tblBookingRefundRequest(BookingId,RequestedAtUtc);
 CREATE INDEX IX_tblBookingRefundRequest_Status_Time ON dbo.tblBookingRefundRequest(Status,RequestedAtUtc);

 CREATE TABLE dbo.tblBookingEmailOutbox(
  Id uniqueidentifier NOT NULL CONSTRAINT PK_tblBookingEmailOutbox PRIMARY KEY,
  BookingId int NOT NULL,EventType tinyint NOT NULL,Recipient nvarchar(254) NOT NULL,Subject nvarchar(255) NOT NULL,HtmlBody nvarchar(max) NOT NULL,
  CreatedAtUtc datetime2(7) NOT NULL,Status tinyint NOT NULL,AttemptCount int NOT NULL,LastAttemptAtUtc datetime2(7) NULL,
  SentAtUtc datetime2(7) NULL,LockedUntilUtc datetime2(7) NULL,LastErrorCode nvarchar(100) NULL,RowVersion rowversion NOT NULL,
  CONSTRAINT UQ_tblBookingEmailOutbox_Event UNIQUE(BookingId,EventType),
  CONSTRAINT FK_tblBookingEmailOutbox_Booking FOREIGN KEY(BookingId) REFERENCES dbo.tblBooking(IdBooking) ON DELETE NO ACTION,
  CONSTRAINT CK_tblBookingEmailOutbox_Event CHECK(EventType IN(1,2)),
  CONSTRAINT CK_tblBookingEmailOutbox_Status CHECK(Status IN(0,1,2,3,4,5)),
  CONSTRAINT CK_tblBookingEmailOutbox_Attempts CHECK(AttemptCount>=0),
  CONSTRAINT CK_tblBookingEmailOutbox_Sent CHECK((Status=2 AND SentAtUtc IS NOT NULL) OR (Status<>2 AND SentAtUtc IS NULL)));
 CREATE INDEX IX_tblBookingEmailOutbox_Status_Time ON dbo.tblBookingEmailOutbox(Status,CreatedAtUtc);

 IF (SELECT COUNT(*) FROM sys.tables WHERE object_id IN(OBJECT_ID(N'dbo.tblBookingConfirmation'),OBJECT_ID(N'dbo.tblBookingRefundRequest'),OBJECT_ID(N'dbo.tblBookingEmailOutbox')))<>3
  OR (SELECT COUNT(*) FROM sys.columns WHERE object_id IN(OBJECT_ID(N'dbo.tblBookingConfirmation'),OBJECT_ID(N'dbo.tblBookingRefundRequest'),OBJECT_ID(N'dbo.tblBookingEmailOutbox')))<>32
  THROW 51704,N'Postflight table/column count mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblBookingConfirmation'),OBJECT_ID(N'dbo.tblBookingRefundRequest'),OBJECT_ID(N'dbo.tblBookingEmailOutbox')) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)<>8
  OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblBookingRefundRequest'),OBJECT_ID(N'dbo.tblBookingEmailOutbox')) AND is_disabled=0 AND is_not_trusted=0)<>8
  THROW 51705,N'Postflight FK/CHECK mismatch.',1;
 EXEC sys.sp_executesql @proof,N'@result nvarchar(max) OUTPUT',@after OUTPUT;
 IF @before COLLATE Latin1_General_100_BIN2<>@after COLLATE Latin1_General_100_BIN2 THROW 51706,N'Protected data changed.',1;
 COMMIT;
 SELECT @before BeforeProof,@after AfterProof,@cutoff LegacyBookingHighWatermark,SYSUTCDATETIME() DeployedAtUtc;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
