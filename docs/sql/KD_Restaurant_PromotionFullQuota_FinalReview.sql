-- REVIEW ONLY. Final schema from EF model/migration operations; no history or backfill.
-- Separate approval and verified backup required. Not a replay of historical migrations.
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @ApprovedServer nvarchar(128)=N'KHACDUC204\SQLEXPRESS', @ApprovedDatabase sysname=N'KD_Restaurant';
IF @@TRANCOUNT<>0 THROW 51300,N'Open transaction. Stop.',1;
IF ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),N'') COLLATE Latin1_General_100_BIN2<>@ApprovedServer COLLATE Latin1_General_100_BIN2
 OR ISNULL(DB_NAME(),N'') COLLATE Latin1_General_100_BIN2<>@ApprovedDatabase COLLATE Latin1_General_100_BIN2 THROW 51301,N'Wrong server/database.',1;

IF ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'')<>N'ONLINE'
 OR ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability')),N'')<>N'READ_WRITE' THROW 51303,N'Not ONLINE/READ_WRITE.',1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF OBJECT_ID(N'dbo.tblPromotionUsage') IS NOT NULL OR COL_LENGTH(N'dbo.tblPromotion',N'MaxUsesPerCustomer') IS NOT NULL OR COL_LENGTH(N'dbo.tblPromotion',N'MaxTotalUses') IS NOT NULL THROW 51304,N'Object already exists; no replay or overwrite.',1;
 IF EXISTS(SELECT 1 FROM sys.objects WHERE name IN(N'FK_tblPromotionUsage_tblCustomer_IdCustomer',N'FK_tblPromotionUsage_tblOrder_IdOrder',N'FK_tblPromotionUsage_tblPromotion_IdPromotion',N'CK_tblPromotionUsage_State',N'CK_tblPromotionUsage_Time',N'PK_tblPromotionUsage',N'CK_tblPromotion_MaxUsesPerCustomer',N'CK_tblPromotion_MaxTotalUses')) THROW 51305,N'Constraint name collision.',1;
 IF EXISTS(SELECT 1 FROM (VALUES (N'tblOrder',N'IdOrder'),(N'tblCustomer',N'IdCustomer'),(N'tblPromotion',N'IdPromotion')) v(t,c) WHERE NOT EXISTS(
  SELECT 1 FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id
  JOIN sys.indexes i ON i.object_id=t.object_id AND i.is_primary_key=1 JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.column_id=c.column_id AND k.key_ordinal=1
  WHERE s.name=N'dbo' AND t.name=v.t AND c.name=v.c AND c.system_type_id=56 AND c.is_nullable=0
  AND (SELECT COUNT(*) FROM sys.index_columns x WHERE x.object_id=i.object_id AND x.index_id=i.index_id AND x.key_ordinal>0)=1)) THROW 51306,N'Parent PK mismatch.',1;
 IF EXISTS(SELECT 1 FROM sys.triggers WHERE parent_class=0 AND is_disabled=0) OR EXISTS(SELECT 1 FROM sys.server_triggers WHERE is_disabled=0) THROW 51307,N'DDL trigger needs review.',1;
 -- Additive deployment may retain a structurally verified legacy Pending snapshot.
 -- No Usage backfill: PromotionUsageService.OccupiedAsync conservatively counts this
 -- snapshot as occupied; existing payment guards keep the Order frozen/unpaid.
 -- Captured, contradictory or unattributed payments still require separate review.
 IF EXISTS(
  SELECT 1 FROM dbo.tblOrderPromotion p WITH(HOLDLOCK)
  JOIN dbo.tblOrder o WITH(HOLDLOCK) ON o.IdOrder=p.IdOrder
  JOIN dbo.tblMomoPayment m WITH(HOLDLOCK) ON m.IdOrder=p.IdOrder
  WHERE (m.State IN(0,3,4) OR (m.State=2 AND m.TransId IS NOT NULL) OR (m.State=1 AND o.PaymentTime IS NULL))
   AND CASE WHEN (
    m.State=0 AND m.TransId IS NULL AND m.ResultCode IS NULL AND m.CompletedAt IS NULL AND o.PaymentTime IS NULL
    AND o.IdCustomer IS NOT NULL AND o.TotalAmount IS NOT NULL AND o.RedeemAmount IS NOT NULL
    AND o.VoidedAtUtc IS NULL AND o.VoidedByUserId IS NULL AND o.VoidReason IS NULL
    AND p.ConfirmedAtUtc IS NOT NULL AND p.EligibleAmount=o.TotalAmount
    AND m.OrderTotal=o.TotalAmount AND m.RedeemAmount=o.RedeemAmount AND m.RedeemPoints=ISNULL(o.PointsRedeemed,0)
    AND m.Amount>0 AND m.Amount=CONVERT(bigint,o.TotalAmount)-p.DiscountAmount-o.RedeemAmount
    AND m.PaymentMethod=o.PaymentMethod
    AND EXISTS(SELECT 1 FROM dbo.tblBooking b JOIN dbo.tblCustomer c ON c.IdCustomer=b.IdCustomer
      JOIN dbo.tblUser u ON u.IdUser=c.IdUser WHERE b.IdBooking=o.IdBooking AND b.IdCustomer=o.IdCustomer
      AND c.IsActive=1 AND u.IsActive=1 AND (SELECT COUNT(*) FROM dbo.tblCustomer cc WHERE cc.IdUser=c.IdUser AND cc.IsActive=1)=1)
    AND o.TotalAmount=(SELECT SUM(CONVERT(bigint,d.Amount)) FROM dbo.tblOrder_detail d WHERE d.IdOrder=o.IdOrder)
    AND NOT EXISTS(SELECT 1 FROM dbo.tblOrder_detail d WHERE d.IdOrder=o.IdOrder AND
      (d.Amount IS NULL OR d.Quantity IS NULL OR d.Quantity<=0 OR d.PriceSale IS NULL OR d.Amount<>CONVERT(bigint,d.Quantity)*d.PriceSale))
   ) THEN 1 ELSE 0 END=0
 ) THROW 51308,N'Legacy promotion payment lacks consistent Pending/owner/snapshot evidence. Stop; no backfill.',1;

EXEC sys.sp_executesql N'ALTER TABLE [dbo].[tblPromotion] ADD [MaxUsesPerCustomer] int NULL;
';
EXEC sys.sp_executesql N'CREATE TABLE [dbo].[tblPromotionUsage] (
    [IdOrder] int NOT NULL,
    [IdPromotion] int NOT NULL,
    [IdCustomer] int NOT NULL,
    [State] tinyint NOT NULL,
    [CreatedAtUtc] datetime2 NOT NULL,
    [UpdatedAtUtc] datetime2 NOT NULL,
    CONSTRAINT [PK_tblPromotionUsage] PRIMARY KEY ([IdOrder], [IdPromotion]),
    CONSTRAINT [CK_tblPromotionUsage_State] CHECK ([State] IN (0, 1, 2)),
    CONSTRAINT [CK_tblPromotionUsage_Time] CHECK ([UpdatedAtUtc] >= [CreatedAtUtc]),
    CONSTRAINT [FK_tblPromotionUsage_tblCustomer_IdCustomer] FOREIGN KEY ([IdCustomer]) REFERENCES [dbo].[tblCustomer] ([IdCustomer]) ON DELETE NO ACTION,
    CONSTRAINT [FK_tblPromotionUsage_tblOrder_IdOrder] FOREIGN KEY ([IdOrder]) REFERENCES [dbo].[tblOrder] ([IdOrder]) ON DELETE NO ACTION,
    CONSTRAINT [FK_tblPromotionUsage_tblPromotion_IdPromotion] FOREIGN KEY ([IdPromotion]) REFERENCES [dbo].[tblPromotion] ([IdPromotion]) ON DELETE NO ACTION
);
';
EXEC sys.sp_executesql N'ALTER TABLE [dbo].[tblPromotion] ADD CONSTRAINT [CK_tblPromotion_MaxUsesPerCustomer] CHECK ([MaxUsesPerCustomer] IS NULL OR [MaxUsesPerCustomer] > 0);
';
EXEC sys.sp_executesql N'CREATE INDEX [IX_tblPromotionUsage_IdCustomer] ON [dbo].[tblPromotionUsage] ([IdCustomer]);
';
EXEC sys.sp_executesql N'CREATE UNIQUE INDEX [IX_tblPromotionUsage_IdOrder] ON [dbo].[tblPromotionUsage] ([IdOrder]) WHERE [State] < 2;
';
EXEC sys.sp_executesql N'CREATE INDEX [IX_tblPromotionUsage_IdPromotion_IdCustomer_State] ON [dbo].[tblPromotionUsage] ([IdPromotion], [IdCustomer], [State]);
';
EXEC sys.sp_executesql N'ALTER TABLE [dbo].[tblPromotion] ADD [MaxTotalUses] int NULL;
';
EXEC sys.sp_executesql N'ALTER TABLE [dbo].[tblPromotion] ADD CONSTRAINT [CK_tblPromotion_MaxTotalUses] CHECK ([MaxTotalUses] IS NULL OR [MaxTotalUses] > 0);
';
 IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblPromotionUsage')) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)<>3 THROW 51309,N'Postflight foreign keys mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID(N'dbo.tblPromotionUsage')) AND is_primary_key=1 AND is_disabled=0)<>1 THROW 51310,N'Postflight PK mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID(N'dbo.tblPromotionUsage')) AND is_primary_key=0 AND is_unique_constraint=0 AND index_id>0 AND is_disabled=0)<>3 THROW 51311,N'Postflight indexes mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.check_constraints WHERE (parent_object_id IN(OBJECT_ID(N'dbo.tblPromotionUsage')) OR (parent_object_id=OBJECT_ID(N'dbo.tblPromotion') AND name IN(N'CK_tblPromotion_MaxUsesPerCustomer',N'CK_tblPromotion_MaxTotalUses'))) AND is_disabled=0 AND is_not_trusted=0)<>4 THROW 51312,N'Postflight CHECK mismatch.',1;
 IF COL_LENGTH(N'dbo.tblPromotion',N'MaxTotalUses')<>4 OR COL_LENGTH(N'dbo.tblPromotion',N'MaxUsesPerCustomer')<>4 THROW 51314,N'Limit columns mismatch.',1;

 IF EXISTS(SELECT 1 FROM dbo.tblPromotionUsage) THROW 51315,N'Unexpected data; no backfill.',1;
 COMMIT;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
