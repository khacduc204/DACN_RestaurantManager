-- REVIEW ONLY. Final schema from EF model/migration operations; no history or backfill.
-- Separate approval and verified backup required. Not a replay of historical migrations.
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @ApprovedServer nvarchar(128)=N'REVIEW_REQUIRED', @ApprovedDatabase sysname=N'REVIEW_REQUIRED';
IF @@TRANCOUNT<>0 THROW 51300,N'Open transaction. Stop.',1;
IF ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),N'') COLLATE Latin1_General_100_BIN2<>@ApprovedServer COLLATE Latin1_General_100_BIN2
 OR ISNULL(DB_NAME(),N'') COLLATE Latin1_General_100_BIN2<>@ApprovedDatabase COLLATE Latin1_General_100_BIN2 THROW 51301,N'Wrong server/database.',1;
IF DB_NAME() NOT LIKE N'KD[_]Demo[_]Isolated[_]%' THROW 51302,N'Isolated demo only.',1;
IF ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'')<>N'ONLINE'
 OR ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability')),N'')<>N'READ_WRITE' THROW 51303,N'Not ONLINE/READ_WRITE.',1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF OBJECT_ID(N'dbo.tblPaymentTender') IS NOT NULL OR OBJECT_ID(N'dbo.tblPaymentMethodAdjustment') IS NOT NULL THROW 51304,N'Object already exists; no replay or overwrite.',1;
 IF EXISTS(SELECT 1 FROM sys.objects WHERE name IN(N'FK_tblPaymentTender_tblOrder_IdOrder',N'FK_tblPaymentTender_tblUser_CreatedByUserId',N'CK_tblPaymentTender_Money',N'CK_tblPaymentTender_State',N'CK_tblPaymentTender_Time',N'AK_tblPaymentTender_Id_IdOrder',N'PK_tblPaymentTender',N'FK_tblPaymentMethodAdjustment_tblOrder_IdOrder',N'FK_tblPaymentMethodAdjustment_tblPaymentTender_PaymentId_IdOrder',N'FK_tblPaymentMethodAdjustment_tblUser_ActorId',N'CK_tblPaymentMethodAdjustment_Values',N'PK_tblPaymentMethodAdjustment')) THROW 51305,N'Constraint name collision.',1;
 IF EXISTS(SELECT 1 FROM (VALUES (N'tblOrder',N'IdOrder'),(N'tblUser',N'IdUser')) v(t,c) WHERE NOT EXISTS(
  SELECT 1 FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id
  JOIN sys.indexes i ON i.object_id=t.object_id AND i.is_primary_key=1 JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.column_id=c.column_id AND k.key_ordinal=1
  WHERE s.name=N'dbo' AND t.name=v.t AND c.name=v.c AND c.system_type_id=56 AND c.is_nullable=0
  AND (SELECT COUNT(*) FROM sys.index_columns x WHERE x.object_id=i.object_id AND x.index_id=i.index_id AND x.key_ordinal>0)=1)) THROW 51306,N'Parent PK mismatch.',1;
 IF EXISTS(SELECT 1 FROM sys.triggers WHERE parent_class=0 AND is_disabled=0) OR EXISTS(SELECT 1 FROM sys.server_triggers WHERE is_disabled=0) THROW 51307,N'DDL trigger needs review.',1;
EXEC sys.sp_executesql N'CREATE TABLE [dbo].[tblPaymentTender] (
    [Id] uniqueidentifier NOT NULL,
    [IdOrder] int NOT NULL,
    [RequestKey] uniqueidentifier NOT NULL,
    [Reference] nvarchar(80) NOT NULL,
    [Method] tinyint NOT NULL,
    [State] tinyint NOT NULL,
    [IsTest] bit NOT NULL,
    [Amount] int NOT NULL,
    [GoodsSnapshot] int NOT NULL,
    [PromotionSnapshot] int NOT NULL,
    [RedeemSnapshot] int NOT NULL,
    [PointsSnapshot] int NOT NULL,
    [PayableSnapshot] int NOT NULL,
    [CreatedByUserId] int NOT NULL,
    [CreatedAtUtc] datetime2 NOT NULL,
    [SucceededAtUtc] datetime2 NULL,
    [RefundedAtUtc] datetime2 NULL,
    [IsDisputed] bit NOT NULL,
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_tblPaymentTender] PRIMARY KEY ([Id]),
    CONSTRAINT [AK_tblPaymentTender_Id_IdOrder] UNIQUE ([Id], [IdOrder]),
    CONSTRAINT [CK_tblPaymentTender_Money] CHECK ([Amount] > 0 AND [GoodsSnapshot] >= 0 AND [PromotionSnapshot] >= 0 AND [RedeemSnapshot] >= 0 AND [PointsSnapshot] >= 0 AND [PayableSnapshot] = CAST([GoodsSnapshot] AS bigint) - [PromotionSnapshot] - [RedeemSnapshot] AND [PayableSnapshot] >= [Amount]),
    CONSTRAINT [CK_tblPaymentTender_State] CHECK ([State] IN (0,1,2,3,4) AND [Method] IN (0,1) AND [IsTest] = 1),
    CONSTRAINT [CK_tblPaymentTender_Time] CHECK (([State] = 1 AND [SucceededAtUtc] IS NOT NULL AND [SucceededAtUtc] >= [CreatedAtUtc]) OR ([State] <> 1 AND [SucceededAtUtc] IS NULL)),
    CONSTRAINT [FK_tblPaymentTender_tblOrder_IdOrder] FOREIGN KEY ([IdOrder]) REFERENCES [dbo].[tblOrder] ([IdOrder]) ON DELETE NO ACTION,
    CONSTRAINT [FK_tblPaymentTender_tblUser_CreatedByUserId] FOREIGN KEY ([CreatedByUserId]) REFERENCES [dbo].[tblUser] ([IdUser]) ON DELETE NO ACTION
);
';
EXEC sys.sp_executesql N'CREATE TABLE [dbo].[tblPaymentMethodAdjustment] (
    [Id] uniqueidentifier NOT NULL,
    [PaymentId] uniqueidentifier NOT NULL,
    [IdOrder] int NOT NULL,
    [RequestKey] uniqueidentifier NOT NULL,
    [Revision] int NOT NULL,
    [BeforeMethod] tinyint NOT NULL,
    [AfterMethod] tinyint NOT NULL,
    [Amount] int NOT NULL,
    [ActorId] int NOT NULL,
    [CreatedAtUtc] datetime2 NOT NULL,
    [Reason] nvarchar(500) NOT NULL,
    [EvidenceReference] nvarchar(200) NULL,
    [BeforeState] tinyint NOT NULL,
    [AfterState] tinyint NOT NULL,
    CONSTRAINT [PK_tblPaymentMethodAdjustment] PRIMARY KEY ([Id]),
    CONSTRAINT [CK_tblPaymentMethodAdjustment_Values] CHECK ([Amount] > 0 AND [Revision] > 0 AND [BeforeMethod] IN (0,1) AND [AfterMethod] IN (0,1) AND [BeforeMethod] <> [AfterMethod] AND [BeforeState] = 1 AND [AfterState] = 1 AND LEN(LTRIM(RTRIM([Reason]))) > 0),
    CONSTRAINT [FK_tblPaymentMethodAdjustment_tblOrder_IdOrder] FOREIGN KEY ([IdOrder]) REFERENCES [dbo].[tblOrder] ([IdOrder]) ON DELETE NO ACTION,
    CONSTRAINT [FK_tblPaymentMethodAdjustment_tblPaymentTender_PaymentId_IdOrder] FOREIGN KEY ([PaymentId], [IdOrder]) REFERENCES [dbo].[tblPaymentTender] ([Id], [IdOrder]) ON DELETE NO ACTION,
    CONSTRAINT [FK_tblPaymentMethodAdjustment_tblUser_ActorId] FOREIGN KEY ([ActorId]) REFERENCES [dbo].[tblUser] ([IdUser]) ON DELETE NO ACTION
);
';
EXEC sys.sp_executesql N'CREATE INDEX [IX_tblPaymentMethodAdjustment_ActorId] ON [dbo].[tblPaymentMethodAdjustment] ([ActorId]);
';
EXEC sys.sp_executesql N'CREATE INDEX [IX_tblPaymentMethodAdjustment_IdOrder] ON [dbo].[tblPaymentMethodAdjustment] ([IdOrder]);
';
EXEC sys.sp_executesql N'CREATE INDEX [IX_tblPaymentMethodAdjustment_PaymentId_IdOrder] ON [dbo].[tblPaymentMethodAdjustment] ([PaymentId], [IdOrder]);
';
EXEC sys.sp_executesql N'CREATE UNIQUE INDEX [IX_tblPaymentMethodAdjustment_PaymentId_Revision] ON [dbo].[tblPaymentMethodAdjustment] ([PaymentId], [Revision]);
';
EXEC sys.sp_executesql N'CREATE UNIQUE INDEX [IX_tblPaymentMethodAdjustment_RequestKey] ON [dbo].[tblPaymentMethodAdjustment] ([RequestKey]);
';
EXEC sys.sp_executesql N'CREATE INDEX [IX_tblPaymentTender_CreatedByUserId] ON [dbo].[tblPaymentTender] ([CreatedByUserId]);
';
EXEC sys.sp_executesql N'CREATE INDEX [IX_tblPaymentTender_IdOrder_State] ON [dbo].[tblPaymentTender] ([IdOrder], [State]);
';
EXEC sys.sp_executesql N'CREATE UNIQUE INDEX [IX_tblPaymentTender_Reference] ON [dbo].[tblPaymentTender] ([Reference]);
';
EXEC sys.sp_executesql N'CREATE UNIQUE INDEX [IX_tblPaymentTender_RequestKey_Method] ON [dbo].[tblPaymentTender] ([RequestKey], [Method]);
';
 IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblPaymentTender'),OBJECT_ID(N'dbo.tblPaymentMethodAdjustment')) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)<>5 THROW 51309,N'Postflight foreign keys mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID(N'dbo.tblPaymentTender'),OBJECT_ID(N'dbo.tblPaymentMethodAdjustment')) AND is_primary_key=1 AND is_disabled=0)<>2 THROW 51310,N'Postflight PK mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID(N'dbo.tblPaymentTender'),OBJECT_ID(N'dbo.tblPaymentMethodAdjustment')) AND is_primary_key=0 AND is_unique_constraint=0 AND index_id>0 AND is_disabled=0)<>9 THROW 51311,N'Postflight indexes mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.check_constraints WHERE (parent_object_id IN(OBJECT_ID(N'dbo.tblPaymentTender'),OBJECT_ID(N'dbo.tblPaymentMethodAdjustment')) ) AND is_disabled=0 AND is_not_trusted=0)<>4 THROW 51312,N'Postflight CHECK mismatch.',1;
 IF NOT EXISTS(SELECT 1 FROM sys.foreign_keys f WHERE f.name=N'FK_tblPaymentMethodAdjustment_tblPaymentTender_PaymentId_IdOrder' AND (SELECT COUNT(*) FROM sys.foreign_key_columns k WHERE k.constraint_object_id=f.object_id)=2) THROW 51313,N'Composite receipt/Order FK required.',1;

 IF EXISTS(SELECT 1 FROM dbo.tblPaymentTender) OR EXISTS(SELECT 1 FROM dbo.tblPaymentMethodAdjustment) THROW 51315,N'Unexpected data; no backfill.',1;
 COMMIT;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
