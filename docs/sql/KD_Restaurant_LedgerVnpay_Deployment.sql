-- APPROVED SCOPE: six additive Payment Ledger / VNPAY / Refund tables only.
-- Generated table/index definitions from EF model-reviewed sources; never a LocalDB script replay.
SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 THROW 51000,'Independent connection without transaction required',1;
IF DB_NAME()<>N'KD_Restaurant' OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS'
 THROW 51000,'Wrong database/server target',1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))<>N'ONLINE' THROW 51000,'Database not ONLINE',1;
 IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblOrder') AND name=N'IdOrder' AND system_type_id=56 AND is_nullable=0)
 OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblUser') AND name=N'IdUser' AND system_type_id=56 AND is_nullable=0)
 THROW 51000,'Prerequisite key type/nullability mismatch',1;
 IF EXISTS(SELECT 1 FROM(VALUES(OBJECT_ID(N'dbo.tblOrder'),N'IdOrder'),(OBJECT_ID(N'dbo.tblUser'),N'IdUser')) required(object_id,column_name)
 WHERE NOT EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
 WHERE i.object_id=required.object_id AND i.is_primary_key=1 AND i.is_disabled=0 AND k.key_ordinal=1 AND c.name=required.column_name
 AND(SELECT COUNT(*) FROM sys.index_columns n WHERE n.object_id=i.object_id AND n.index_id=i.index_id AND n.key_ordinal>0)=1)) THROW 51000,'Prerequisite PK mismatch',1;
IF OBJECT_ID(N'dbo.tblOrderPayment') IS NOT NULL THROW 51000,'Unexpected existing tblOrderPayment; stop for compatibility inspection',1;
CREATE TABLE [dbo].[tblOrderPayment] (
    [Id] uniqueidentifier NOT NULL,
    [IdOrder] int NOT NULL,
    [RequestIdempotencyKey] uniqueidentifier NOT NULL,
    [PaymentMethod] tinyint NOT NULL,
    [PaymentProvider] tinyint NOT NULL,
    [Status] tinyint NOT NULL,
    [Amount] int NOT NULL,
    [Currency] char(3) NOT NULL,
    [GoodsSnapshot] int NOT NULL,
    [PromotionSnapshot] int NOT NULL,
    [RedeemSnapshot] int NOT NULL,
    [PointsSnapshot] int NOT NULL,
    [PayableSnapshot] int NOT NULL,
    [ActorId] int NOT NULL,
    [CreatedAtUtc] datetime2 NOT NULL,
    [ConfirmedAtUtc] datetime2 NULL,
    [Evidence] nvarchar(200) NULL,
    [IsDisputed] bit NOT NULL,
    [RefundedAtUtc] datetime2 NULL,
    [ReconciledAtUtc] datetime2 NULL,
    [ClosedAtUtc] datetime2 NULL,
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_tblOrderPayment] PRIMARY KEY ([Id]),
    CONSTRAINT [AK_tblOrderPayment_Id_IdOrder] UNIQUE ([Id], [IdOrder]),
    CONSTRAINT [CK_tblOrderPayment_BankEvidence] CHECK (PaymentMethod<>1 OR LEN(LTRIM(RTRIM(COALESCE(Evidence,''))))>0),
    CONSTRAINT [CK_tblOrderPayment_Codes] CHECK (Status IN(0,1,2,3,4,5) AND ((PaymentMethod IN(0,1) AND PaymentProvider=0) OR (PaymentMethod=2 AND PaymentProvider=1))),
    CONSTRAINT [CK_tblOrderPayment_Confirmation] CHECK ((Status=1 AND ConfirmedAtUtc IS NOT NULL AND ConfirmedAtUtc>=CreatedAtUtc) OR (Status<>1 AND ConfirmedAtUtc IS NULL)),
    CONSTRAINT [CK_tblOrderPayment_Money] CHECK (Amount>0 AND GoodsSnapshot>=0 AND PromotionSnapshot>=0 AND RedeemSnapshot>=0 AND PointsSnapshot>=0 AND PayableSnapshot=CAST(GoodsSnapshot AS bigint)-PromotionSnapshot-RedeemSnapshot AND Amount<=PayableSnapshot AND Currency='VND'),
    CONSTRAINT [FK_tblOrderPayment_tblOrder_IdOrder] FOREIGN KEY ([IdOrder]) REFERENCES [dbo].[tblOrder] ([IdOrder]),
    CONSTRAINT [FK_tblOrderPayment_tblUser_ActorId] FOREIGN KEY ([ActorId]) REFERENCES [dbo].[tblUser] ([IdUser])
);
CREATE INDEX [IX_tblOrderPayment_ActorId] ON [dbo].[tblOrderPayment] ([ActorId]);
CREATE INDEX [IX_tblOrderPayment_IdOrder_Status] ON [dbo].[tblOrderPayment] ([IdOrder], [Status]);
CREATE UNIQUE INDEX [IX_tblOrderPayment_RequestIdempotencyKey] ON [dbo].[tblOrderPayment] ([RequestIdempotencyKey]);

IF OBJECT_ID(N'dbo.tblOrderPaymentAdjustment') IS NOT NULL THROW 51000,'Unexpected existing tblOrderPaymentAdjustment; stop for compatibility inspection',1;
CREATE TABLE [dbo].[tblOrderPaymentAdjustment] (
    [Id] uniqueidentifier NOT NULL,
    [IdOrderPayment] uniqueidentifier NOT NULL,
    [IdOrder] int NOT NULL,
    [RequestIdempotencyKey] uniqueidentifier NOT NULL,
    [Revision] int NOT NULL,
    [BeforeMethod] tinyint NOT NULL,
    [AfterMethod] tinyint NOT NULL,
    [Amount] int NOT NULL,
    [ActorId] int NOT NULL,
    [AdjustedAtUtc] datetime2 NOT NULL,
    [OriginalConfirmedAtUtc] datetime2 NOT NULL,
    [Reason] nvarchar(500) NOT NULL,
    [Evidence] nvarchar(200) NOT NULL,
    CONSTRAINT [PK_tblOrderPaymentAdjustment] PRIMARY KEY ([Id]),
    CONSTRAINT [CK_tblOrderPaymentAdjustment_Values] CHECK (Amount>0 AND Revision>0 AND BeforeMethod IN(0,1) AND AfterMethod IN(0,1) AND BeforeMethod<>AfterMethod AND LEN(LTRIM(RTRIM(Reason)))>0 AND LEN(LTRIM(RTRIM(Evidence)))>0),
    CONSTRAINT [CK_tblOrderPaymentAdjustment_Window] CHECK (AdjustedAtUtc>=OriginalConfirmedAtUtc AND AdjustedAtUtc<=DATEADD(minute,60,OriginalConfirmedAtUtc)),
    CONSTRAINT [FK_tblOrderPaymentAdjustment_tblOrderPayment_IdOrderPayment_IdOrder] FOREIGN KEY ([IdOrderPayment], [IdOrder]) REFERENCES [dbo].[tblOrderPayment] ([Id], [IdOrder]),
    CONSTRAINT [FK_tblOrderPaymentAdjustment_tblUser_ActorId] FOREIGN KEY ([ActorId]) REFERENCES [dbo].[tblUser] ([IdUser])
);
CREATE INDEX [IX_tblOrderPaymentAdjustment_ActorId] ON [dbo].[tblOrderPaymentAdjustment] ([ActorId]);
CREATE INDEX [IX_tblOrderPaymentAdjustment_IdOrder_AdjustedAtUtc] ON [dbo].[tblOrderPaymentAdjustment] ([IdOrder], [AdjustedAtUtc]);
CREATE INDEX [IX_tblOrderPaymentAdjustment_IdOrderPayment_IdOrder] ON [dbo].[tblOrderPaymentAdjustment] ([IdOrderPayment], [IdOrder]);
CREATE UNIQUE INDEX [IX_tblOrderPaymentAdjustment_IdOrderPayment_Revision] ON [dbo].[tblOrderPaymentAdjustment] ([IdOrderPayment], [Revision]);
CREATE UNIQUE INDEX [IX_tblOrderPaymentAdjustment_RequestIdempotencyKey] ON [dbo].[tblOrderPaymentAdjustment] ([RequestIdempotencyKey]);

IF OBJECT_ID(N'dbo.tblVnpayPayment') IS NOT NULL THROW 51000,'Unexpected existing tblVnpayPayment; stop for compatibility inspection',1;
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
    CONSTRAINT [CK_tblVnpayPayment_Success] CHECK ((State=2 AND ConfirmedAtUtc IS NOT NULL AND IpnReceivedAtUtc IS NOT NULL AND TransactionNo IS NOT NULL AND ResponseCode IS NOT NULL AND TransactionStatus IS NOT NULL AND ResponseCode='00' AND TransactionStatus='00') OR (State<>2 AND ConfirmedAtUtc IS NULL)),
    CONSTRAINT [FK_tblVnpayPayment_tblOrderPayment_OrderPaymentId_IdOrder] FOREIGN KEY ([OrderPaymentId], [IdOrder]) REFERENCES [dbo].[tblOrderPayment] ([Id], [IdOrder]),
    CONSTRAINT [FK_tblVnpayPayment_tblUser_CustomerUserId] FOREIGN KEY ([CustomerUserId]) REFERENCES [dbo].[tblUser] ([IdUser])
);
CREATE INDEX [IX_tblVnpayPayment_CustomerUserId] ON [dbo].[tblVnpayPayment] ([CustomerUserId]);
CREATE UNIQUE INDEX [IX_tblVnpayPayment_Environment_TmnCode_TransactionNo] ON [dbo].[tblVnpayPayment] ([Environment], [TmnCode], [TransactionNo]) WHERE [TransactionNo] IS NOT NULL;
CREATE INDEX [IX_tblVnpayPayment_IdOrder_State] ON [dbo].[tblVnpayPayment] ([IdOrder], [State]);
CREATE UNIQUE INDEX [IX_tblVnpayPayment_OrderPaymentId] ON [dbo].[tblVnpayPayment] ([OrderPaymentId]);
CREATE INDEX [IX_tblVnpayPayment_OrderPaymentId_IdOrder] ON [dbo].[tblVnpayPayment] ([OrderPaymentId], [IdOrder]);
CREATE UNIQUE INDEX [IX_tblVnpayPayment_TxnRef] ON [dbo].[tblVnpayPayment] ([TxnRef]);

IF OBJECT_ID(N'dbo.tblVnpayIpnEvent') IS NOT NULL THROW 51000,'Unexpected existing tblVnpayIpnEvent; stop for compatibility inspection',1;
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

IF OBJECT_ID(N'dbo.tblVnpayRefund') IS NOT NULL THROW 51000,'Unexpected existing tblVnpayRefund; stop for compatibility inspection',1;
CREATE TABLE [dbo].[tblVnpayRefund] (
    [Id] uniqueidentifier NOT NULL,
    [RequestKey] uniqueidentifier NOT NULL,
    [RequestId] nvarchar(32) NOT NULL,
    [VnpayPaymentId] uniqueidentifier NOT NULL,
    [OrderPaymentId] uniqueidentifier NOT NULL,
    [IdOrder] int NOT NULL,
    [Amount] int NOT NULL,
    [CapturedSnapshot] int NOT NULL,
    [TransactionType] char(2) NOT NULL,
    [Reason] nvarchar(500) NOT NULL,
    [ActorId] int NOT NULL,
    [CreatedAtUtc] datetime2 NOT NULL,
    [State] tinyint NOT NULL,
    [CompletedAtUtc] datetime2 NULL,
    [ResponseCode] char(2) NULL,
    [TransactionStatus] char(2) NULL,
    [ProviderTransactionNo] nvarchar(20) NULL,
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_tblVnpayRefund] PRIMARY KEY ([Id]),
    CONSTRAINT [CK_tblVnpayRefund_Amount] CHECK (Amount>0 AND CapturedSnapshot>0 AND Amount<=CapturedSnapshot AND (TransactionType='03' OR (TransactionType='02' AND Amount=CapturedSnapshot))),
    CONSTRAINT [CK_tblVnpayRefund_State] CHECK (State IN(0,1,2,3) AND TransactionType IN('02','03') AND LEN(RequestId)=32 AND ActorId>0 AND IdOrder>0 AND LEN(LTRIM(RTRIM(Reason)))>=5 AND RequestKey<>'00000000-0000-0000-0000-000000000000'),
    CONSTRAINT [CK_tblVnpayRefund_Success] CHECK ((State=2 AND CompletedAtUtc IS NOT NULL AND CompletedAtUtc>=CreatedAtUtc AND ProviderTransactionNo IS NOT NULL AND LEN(ProviderTransactionNo)>0 AND ResponseCode IS NOT NULL AND ResponseCode='00' AND TransactionStatus IS NOT NULL AND TransactionStatus='00') OR (State<>2 AND CompletedAtUtc IS NULL)),
    CONSTRAINT [FK_tblVnpayRefund_tblOrderPayment_OrderPaymentId_IdOrder] FOREIGN KEY ([OrderPaymentId], [IdOrder]) REFERENCES [dbo].[tblOrderPayment] ([Id], [IdOrder]),
    CONSTRAINT [FK_tblVnpayRefund_tblUser_ActorId] FOREIGN KEY ([ActorId]) REFERENCES [dbo].[tblUser] ([IdUser]),
    CONSTRAINT [FK_tblVnpayRefund_tblVnpayPayment_VnpayPaymentId] FOREIGN KEY ([VnpayPaymentId]) REFERENCES [dbo].[tblVnpayPayment] ([Id])
);
CREATE INDEX [IX_tblVnpayRefund_ActorId] ON [dbo].[tblVnpayRefund] ([ActorId]);
CREATE INDEX [IX_tblVnpayRefund_OrderPaymentId_IdOrder] ON [dbo].[tblVnpayRefund] ([OrderPaymentId], [IdOrder]);
CREATE UNIQUE INDEX [IX_tblVnpayRefund_ProviderTransactionNo] ON [dbo].[tblVnpayRefund] ([ProviderTransactionNo]) WHERE [ProviderTransactionNo] IS NOT NULL;
CREATE UNIQUE INDEX [IX_tblVnpayRefund_RequestId] ON [dbo].[tblVnpayRefund] ([RequestId]);
CREATE UNIQUE INDEX [IX_tblVnpayRefund_RequestKey] ON [dbo].[tblVnpayRefund] ([RequestKey]);
CREATE INDEX [IX_tblVnpayRefund_VnpayPaymentId_State] ON [dbo].[tblVnpayRefund] ([VnpayPaymentId], [State]);

IF OBJECT_ID(N'dbo.tblVnpayRefundAudit') IS NOT NULL THROW 51000,'Unexpected existing tblVnpayRefundAudit; stop for compatibility inspection',1;
CREATE TABLE [dbo].[tblVnpayRefundAudit] (
    [Id] uniqueidentifier NOT NULL,
    [RefundId] uniqueidentifier NOT NULL,
    [Fingerprint] char(64) NOT NULL,
    [Outcome] nvarchar(40) NOT NULL,
    [AmountDelta] int NOT NULL,
    [RecordedAtUtc] datetime2 NOT NULL,
    CONSTRAINT [PK_tblVnpayRefundAudit] PRIMARY KEY ([Id]),
    CONSTRAINT [CK_tblVnpayRefundAudit_Delta] CHECK ((Outcome='SUCCEEDED' AND AmountDelta<0) OR (Outcome<>'SUCCEEDED' AND AmountDelta=0)),
    CONSTRAINT [FK_tblVnpayRefundAudit_tblVnpayRefund_RefundId] FOREIGN KEY ([RefundId]) REFERENCES [dbo].[tblVnpayRefund] ([Id])
);
CREATE UNIQUE INDEX [IX_tblVnpayRefundAudit_RefundId] ON [dbo].[tblVnpayRefundAudit] ([RefundId]) WHERE [AmountDelta]<0;
CREATE UNIQUE INDEX [IX_tblVnpayRefundAudit_RefundId_Fingerprint] ON [dbo].[tblVnpayRefundAudit] ([RefundId], [Fingerprint]);
 IF(SELECT COUNT(*) FROM sys.tables WHERE schema_id=SCHEMA_ID(N'dbo') AND name IN(N'tblOrderPayment',N'tblOrderPaymentAdjustment',N'tblVnpayPayment',N'tblVnpayIpnEvent',N'tblVnpayRefund',N'tblVnpayRefundAudit'))<>6 THROW 51000,'Missing tables after creation',1;
 IF(SELECT COUNT(*) FROM sys.key_constraints WHERE type='PK' AND parent_object_id IN(OBJECT_ID(N'dbo.tblOrderPayment'),OBJECT_ID(N'dbo.tblOrderPaymentAdjustment'),OBJECT_ID(N'dbo.tblVnpayPayment'),OBJECT_ID(N'dbo.tblVnpayIpnEvent'),OBJECT_ID(N'dbo.tblVnpayRefund'),OBJECT_ID(N'dbo.tblVnpayRefundAudit')))<>6 THROW 51000,'PK count mismatch',1;
 IF(SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblOrderPayment'),OBJECT_ID(N'dbo.tblOrderPaymentAdjustment'),OBJECT_ID(N'dbo.tblVnpayPayment'),OBJECT_ID(N'dbo.tblVnpayIpnEvent'),OBJECT_ID(N'dbo.tblVnpayRefund'),OBJECT_ID(N'dbo.tblVnpayRefundAudit')) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)<>11 THROW 51000,'FK count mismatch',1;
 IF(SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblOrderPayment'),OBJECT_ID(N'dbo.tblOrderPaymentAdjustment'),OBJECT_ID(N'dbo.tblVnpayPayment'),OBJECT_ID(N'dbo.tblVnpayIpnEvent'),OBJECT_ID(N'dbo.tblVnpayRefund'),OBJECT_ID(N'dbo.tblVnpayRefundAudit')) AND is_disabled=0 AND is_not_trusted=0)<>14 THROW 51000,'CHECK count mismatch',1;
 COMMIT;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;