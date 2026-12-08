-- PROPOSAL ONLY: NOT EXECUTED. Exact existing LocalDB fixture only; never Production.
-- Generated from current EF model, not an EF migration. No old tables/history are changed.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME()<>N'KD_LedgerPhase1_Test_f6804b8b13ab47b996671509a19a7b26'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'') NOT LIKE N'LOCALDB#%'
 THROW 51000, 'Wrong target; LocalDB fixture required', 1;
IF @@TRANCOUNT<>0 THROW 51001, 'Open transaction; stop', 1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'')<>N'ONLINE'
  THROW 51002, 'Database not online', 1;
 IF OBJECT_ID(N'dbo.tblVnpayPayment',N'U') IS NOT NULL OR OBJECT_ID(N'dbo.tblVnpayIpnEvent',N'U') IS NOT NULL
  THROW 51003, 'Provider objects already exist; inspect without overwriting', 1;
 IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblUser') AND name=N'IdUser' AND system_type_id=56 AND is_nullable=0)
  THROW 51004, 'User key type mismatch', 1;
 IF NOT EXISTS(SELECT 1 FROM sys.key_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.tblOrderPayment') AND name=N'AK_tblOrderPayment_Id_IdOrder')
  THROW 51005, 'Ledger composite key missing', 1;

CREATE TABLE [dbo].[tblVnpayPayment] (
    [Id] uniqueidentifier NOT NULL,
    [OrderPaymentId] uniqueidentifier NOT NULL,
    [IdOrder] int NOT NULL,
    [CustomerUserId] int NOT NULL,
    [TxnRef] nvarchar(32) NOT NULL,
    [TmnCode] nvarchar(8) NOT NULL,
    [Environment] nvarchar(10) NOT NULL,
    [OrderInfo] nvarchar(255) NOT NULL,
    [TransactionNo] nvarchar(20) NULL,
    [Amount] int NOT NULL,
    [Currency] char(3) NOT NULL,
    [State] tinyint NOT NULL,
    [CreatedAtUtc] datetime2 NOT NULL,
    [ExpiresAtUtc] datetime2 NOT NULL,
    [ConfirmedAtUtc] datetime2 NULL,
    [IpnReceivedAtUtc] datetime2 NULL,
    [ResponseCode] char(2) NULL,
    [TransactionStatus] char(2) NULL,
    [ReviewReason] nvarchar(100) NULL,
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_tblVnpayPayment] PRIMARY KEY ([Id]),
    CONSTRAINT [CK_tblVnpayPayment_Money] CHECK (Amount>0 AND Currency='VND'),
    CONSTRAINT [CK_tblVnpayPayment_State] CHECK (State IN(0,1,2,3,4,5) AND ExpiresAtUtc>CreatedAtUtc AND Environment IN('Sandbox','Production')),
    CONSTRAINT [CK_tblVnpayPayment_Success] CHECK ((State=2 AND ConfirmedAtUtc IS NOT NULL AND IpnReceivedAtUtc IS NOT NULL AND TransactionNo IS NOT NULL AND ResponseCode='00' AND TransactionStatus='00') OR (State<>2 AND ConfirmedAtUtc IS NULL)),
    CONSTRAINT [FK_tblVnpayPayment_tblOrderPayment_OrderPaymentId_IdOrder] FOREIGN KEY ([OrderPaymentId], [IdOrder]) REFERENCES [dbo].[tblOrderPayment] ([Id], [IdOrder]),
    CONSTRAINT [FK_tblVnpayPayment_tblUser_CustomerUserId] FOREIGN KEY ([CustomerUserId]) REFERENCES [tblUser] ([IdUser])
);


CREATE TABLE [dbo].[tblVnpayIpnEvent] (
    [Id] uniqueidentifier NOT NULL,
    [VnpayPaymentId] uniqueidentifier NOT NULL,
    [Fingerprint] char(64) NOT NULL,
    [AmountMinor] bigint NOT NULL,
    [TransactionNo] nvarchar(20) NULL,
    [ResponseCode] char(2) NOT NULL,
    [TransactionStatus] char(2) NOT NULL,
    [ReceivedAtUtc] datetime2 NOT NULL,
    [Outcome] nvarchar(100) NOT NULL,
    CONSTRAINT [PK_tblVnpayIpnEvent] PRIMARY KEY ([Id]),
    CONSTRAINT [CK_tblVnpayIpnEvent_Amount] CHECK (AmountMinor>=0),
    CONSTRAINT [FK_tblVnpayIpnEvent_tblVnpayPayment_VnpayPaymentId] FOREIGN KEY ([VnpayPaymentId]) REFERENCES [dbo].[tblVnpayPayment] ([Id])
);


CREATE UNIQUE INDEX [IX_tblVnpayIpnEvent_VnpayPaymentId_Fingerprint] ON [dbo].[tblVnpayIpnEvent] ([VnpayPaymentId], [Fingerprint]);


CREATE INDEX [IX_tblVnpayPayment_CustomerUserId] ON [dbo].[tblVnpayPayment] ([CustomerUserId]);


CREATE UNIQUE INDEX [IX_tblVnpayPayment_Environment_TmnCode_TransactionNo] ON [dbo].[tblVnpayPayment] ([Environment], [TmnCode], [TransactionNo]) WHERE [TransactionNo] IS NOT NULL;


CREATE INDEX [IX_tblVnpayPayment_IdOrder_State] ON [dbo].[tblVnpayPayment] ([IdOrder], [State]);


CREATE UNIQUE INDEX [IX_tblVnpayPayment_OrderPaymentId] ON [dbo].[tblVnpayPayment] ([OrderPaymentId]);


CREATE INDEX [IX_tblVnpayPayment_OrderPaymentId_IdOrder] ON [dbo].[tblVnpayPayment] ([OrderPaymentId], [IdOrder]);


CREATE UNIQUE INDEX [IX_tblVnpayPayment_TxnRef] ON [dbo].[tblVnpayPayment] ([TxnRef]);

 IF OBJECT_ID(N'dbo.tblVnpayPayment',N'U') IS NULL OR OBJECT_ID(N'dbo.tblVnpayIpnEvent',N'U') IS NULL
  THROW 51006, 'Post-create verification failed', 1;
 IF (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayPayment'),OBJECT_ID(N'dbo.tblVnpayIpnEvent')) AND is_disabled=0 AND is_not_trusted=0)<>4
  THROW 51007, 'Provider CHECK verification failed', 1;
 IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayPayment'),OBJECT_ID(N'dbo.tblVnpayIpnEvent')) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)<>3
  THROW 51008, 'Provider FK verification failed', 1;
 COMMIT TRANSACTION;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;