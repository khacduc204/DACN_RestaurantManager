-- PROPOSAL ONLY: NOT EXECUTED. Add TWO refund tables on the exact P32 LocalDB fixture.
-- No migration/history/seed, no existing-table ALTER, no application or API call.
SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 THROW 51000,'An independent connection without open transaction is required',1;
IF DB_NAME()<>N'KD_VnpaySandbox_P32_Test_45d6f72f971446c6a2f52f34e9d59308'
 OR CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')) NOT LIKE N'LOCALDB#%'
 THROW 51000,'Wrong target: exact P32 LocalDB fixture only',1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))<>N'ONLINE' THROW 51000,'Database not ONLINE',1;
 IF OBJECT_ID(N'dbo.tblVnpayRefund') IS NOT NULL OR OBJECT_ID(N'dbo.tblVnpayRefundAudit') IS NOT NULL
  THROW 51000,'Refund objects already exist; stop without overwrite',1;
 IF OBJECT_ID(N'dbo.tblVnpayPayment',N'U') IS NULL OR OBJECT_ID(N'dbo.tblOrderPayment',N'U') IS NULL OR OBJECT_ID(N'dbo.tblUser',N'U') IS NULL
  THROW 51000,'Missing prerequisite',1;
 IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblVnpayPayment') AND name=N'Id' AND system_type_id=36 AND is_nullable=0)
 OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblOrderPayment') AND name=N'Id' AND system_type_id=36 AND is_nullable=0)
 OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblOrderPayment') AND name=N'IdOrder' AND system_type_id=56 AND is_nullable=0)
 OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblUser') AND name=N'IdUser' AND system_type_id=56 AND is_nullable=0)
  THROW 51000,'Prerequisite key types/nullability mismatch',1;
 IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.tblOrderPayment') AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0
   AND (SELECT COUNT(*) FROM sys.index_columns k WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal>0)=2
   AND EXISTS(SELECT 1 FROM sys.index_columns k JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1 AND c.name=N'Id')
   AND EXISTS(SELECT 1 FROM sys.index_columns k JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=2 AND c.name=N'IdOrder'))
  THROW 51000,'Missing exact receipt composite unique key',1;
 IF EXISTS(SELECT 1 FROM (VALUES(OBJECT_ID(N'dbo.tblUser'),N'IdUser'),(OBJECT_ID(N'dbo.tblVnpayPayment'),N'Id')) required(object_id,column_name)
  WHERE NOT EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
   WHERE i.object_id=required.object_id AND i.is_primary_key=1 AND i.is_disabled=0 AND k.key_ordinal=1 AND c.name=required.column_name
    AND (SELECT COUNT(*) FROM sys.index_columns n WHERE n.object_id=i.object_id AND n.index_id=i.index_id AND n.key_ordinal>0)=1))
  THROW 51000,'Missing exact prerequisite primary key',1;
 IF EXISTS(SELECT 1 FROM sys.objects WHERE schema_id=SCHEMA_ID(N'dbo') AND name IN(N'PK_tblVnpayRefund',N'FK_tblVnpayRefund_tblUser_ActorId',N'FK_tblVnpayRefund_tblVnpayPayment_VnpayPaymentId',N'FK_tblVnpayRefund_tblOrderPayment_OrderPaymentId_IdOrder',N'CK_tblVnpayRefund_Amount',N'CK_tblVnpayRefund_State',N'CK_tblVnpayRefund_Success',N'PK_tblVnpayRefundAudit',N'FK_tblVnpayRefundAudit_tblVnpayRefund_RefundId',N'CK_tblVnpayRefundAudit_Delta')) THROW 51000,'Constraint name collision',1;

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

CREATE INDEX [IX_tblVnpayRefund_ActorId] ON [dbo].[tblVnpayRefund] ([ActorId]);

CREATE INDEX [IX_tblVnpayRefund_OrderPaymentId_IdOrder] ON [dbo].[tblVnpayRefund] ([OrderPaymentId], [IdOrder]);

CREATE UNIQUE INDEX [IX_tblVnpayRefund_ProviderTransactionNo] ON [dbo].[tblVnpayRefund] ([ProviderTransactionNo]) WHERE [ProviderTransactionNo] IS NOT NULL;

CREATE UNIQUE INDEX [IX_tblVnpayRefund_RequestId] ON [dbo].[tblVnpayRefund] ([RequestId]);

CREATE UNIQUE INDEX [IX_tblVnpayRefund_RequestKey] ON [dbo].[tblVnpayRefund] ([RequestKey]);

CREATE INDEX [IX_tblVnpayRefund_VnpayPaymentId_State] ON [dbo].[tblVnpayRefund] ([VnpayPaymentId], [State]);

CREATE UNIQUE INDEX [IX_tblVnpayRefundAudit_RefundId] ON [dbo].[tblVnpayRefundAudit] ([RefundId]) WHERE [AmountDelta]<0;

CREATE UNIQUE INDEX [IX_tblVnpayRefundAudit_RefundId_Fingerprint] ON [dbo].[tblVnpayRefundAudit] ([RefundId], [Fingerprint]);
 IF (SELECT COUNT(*) FROM sys.key_constraints WHERE type='PK' AND parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayRefund'),OBJECT_ID(N'dbo.tblVnpayRefundAudit')))<>2 THROW 51000,'PK postcheck failed',1;
 IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayRefund'),OBJECT_ID(N'dbo.tblVnpayRefundAudit')) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)<>4 THROW 51000,'FK postcheck failed',1;
 IF (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayRefund'),OBJECT_ID(N'dbo.tblVnpayRefundAudit')) AND is_disabled=0 AND is_not_trusted=0)<>4 THROW 51000,'CHECK postcheck failed',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID(N'dbo.tblVnpayRefund'),OBJECT_ID(N'dbo.tblVnpayRefundAudit')) AND is_primary_key=0 AND index_id>0 AND is_disabled=0)<>8 THROW 51000,'Index postcheck failed',1;
 COMMIT;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;