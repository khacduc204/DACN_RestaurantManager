-- Delivery foundation only. Git baseline: 8575e57. No checkout, provider call or seed.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 10000;
IF @@TRANCOUNT<>0 OR DB_NAME()<>N'KD_Restaurant' OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS'
 OR DATABASEPROPERTYEX(DB_NAME(),'Status')<>N'ONLINE' THROW 51000,'Wrong target/state',1;
DECLARE @backup nvarchar(4000)=N'C:\Program Files\Microsoft SQL Server\MSSQL16.SQLEXPRESS\MSSQL\Backup\KD_Restaurant_Pre_DeliveryFoundation_20261204_211317228_3f71d4f505a94426ad5f3386b20885b9.bak';
RESTORE VERIFYONLY FROM DISK=@backup WITH CHECKSUM;
BEGIN TRY
 BEGIN TRANSACTION;
 IF EXISTS(SELECT 1 FROM sys.objects WHERE schema_id=SCHEMA_ID('dbo') AND name IN('tblBranchDeliverySetting','tblOrderDelivery','tblOrderDeliveryEvent'))
  OR COL_LENGTH('dbo.tblOrder','OrderType') IS NOT NULL OR COL_LENGTH('dbo.tblOrder','DeliveryFeeAmount') IS NOT NULL
  OR COL_LENGTH('dbo.tblOrderPayment','DeliveryFeeSnapshot') IS NOT NULL OR COL_LENGTH('dbo.tblPromotion','OrderTypeScope') IS NOT NULL
  OR COL_LENGTH('dbo.tblOrderPromotion','OrderTypeScopeSnapshot') IS NOT NULL THROW 51001,'Unexpected existing delivery schema; stop',1;
 IF EXISTS(SELECT 1 FROM (VALUES('tblOrder','IdOrder'),('tblBranch','IdBranch'),('tblUser','IdUser'))v(t,c)
   WHERE NOT EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID('dbo.'+v.t) AND c.name=v.c AND c.system_type_id=56 AND c.is_nullable=0)
   OR NOT EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
       WHERE i.object_id=OBJECT_ID('dbo.'+v.t) AND i.is_primary_key=1 AND k.key_ordinal=1 AND COL_NAME(k.object_id,k.column_id)=v.c
       AND (SELECT COUNT(*) FROM sys.index_columns z WHERE z.object_id=i.object_id AND z.index_id=i.index_id AND z.key_ordinal>0)=1))
  THROW 51002,'Prerequisite PK/type mismatch',1;
 IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.tblOrderPayment') AND name='CK_tblOrderPayment_Money'
   AND is_disabled=0 AND is_not_trusted=0 AND CONVERT(varchar(64),HASHBYTES('SHA2_256',definition),2)='2C6BCF886C3FEC6705EBB7061482758051DEC22E081B7CCB98A6FFD4699CA3AC')
  THROW 51003,'Ledger money CHECK differs from reviewed schema',1;
 IF EXISTS(SELECT 1 FROM dbo.tblOrderPayment WHERE Amount<=0 OR GoodsSnapshot<0 OR PromotionSnapshot<0 OR RedeemSnapshot<0 OR PointsSnapshot<0
   OR CONVERT(bigint,PromotionSnapshot)+RedeemSnapshot>GoodsSnapshot OR PayableSnapshot<>CONVERT(bigint,GoodsSnapshot)-PromotionSnapshot-RedeemSnapshot)
  THROW 51004,'Historical ledger violates extended invariant',1;
 -- Capture every pre-existing column, including immutable receipt and promotion snapshots.
 -- No business INSERT/UPDATE/DELETE. These INSERT/UPDATE statements target a table variable only.
 DECLARE @baseline TABLE(n int PRIMARY KEY,t sysname,k sysname,cols nvarchar(max),rows_before bigint,digest varbinary(32));
 INSERT @baseline(n,t,k) VALUES(1,'tblOrder','IdOrder'),(2,'tblOrder_detail','Id'),(3,'tblOrderPayment','Id'),
   (4,'tblPromotion','IdPromotion'),(5,'tblOrderPromotion','IdOrder'),(6,'tblMomoPayment','Id'),(7,'__EFMigrationsHistory','MigrationId');
 DECLARE @i int=1,@table sysname,@key sysname,@cols nvarchar(max),@sql nvarchar(max),@rows bigint,@hash varbinary(32);
 WHILE @i<=7
 BEGIN
  SELECT @table=t,@key=k FROM @baseline WHERE n=@i;
  IF OBJECT_ID('dbo.'+@table,'U') IS NULL THROW 51005,'Missing baseline table',1;
  SELECT @cols=STRING_AGG(CONVERT(nvarchar(max),QUOTENAME(name)),N',') WITHIN GROUP(ORDER BY column_id) FROM sys.columns WHERE object_id=OBJECT_ID('dbo.'+@table);
  SET @sql=N'SELECT @n=COUNT_BIG(*) FROM dbo.'+QUOTENAME(@table)+N' WITH(TABLOCK,HOLDLOCK); DECLARE @j nvarchar(max)=(SELECT '+@cols+N' FROM dbo.'+QUOTENAME(@table)+N' ORDER BY '+QUOTENAME(@key)+N' FOR JSON PATH,INCLUDE_NULL_VALUES); SET @h=HASHBYTES(''SHA2_256'',CONVERT(varbinary(max),@j));';
  EXEC sys.sp_executesql @sql,N'@n bigint OUTPUT,@h varbinary(32) OUTPUT',@n=@rows OUTPUT,@h=@hash OUTPUT;
  UPDATE @baseline SET cols=@cols,rows_before=@rows,digest=@hash WHERE n=@i;
  SET @i+=1;
 END;
 ALTER TABLE dbo.tblOrder ADD OrderType tinyint NOT NULL CONSTRAINT DF_tblOrder_OrderType DEFAULT(1) WITH VALUES,
   DeliveryFeeAmount int NOT NULL CONSTRAINT DF_tblOrder_DeliveryFeeAmount DEFAULT(0) WITH VALUES;
 ALTER TABLE dbo.tblOrderPayment ADD DeliveryFeeSnapshot int NOT NULL CONSTRAINT DF_tblOrderPayment_DeliveryFeeSnapshot DEFAULT(0) WITH VALUES;
 ALTER TABLE dbo.tblPromotion ADD OrderTypeScope tinyint NOT NULL CONSTRAINT DF_tblPromotion_OrderTypeScope DEFAULT(1) WITH VALUES;
 ALTER TABLE dbo.tblOrderPromotion ADD OrderTypeScopeSnapshot tinyint NOT NULL CONSTRAINT DF_tblOrderPromotion_OrderTypeScope DEFAULT(1) WITH VALUES;
 -- Tables/indexes below are exported from the EF model, not migration replay.

CREATE TABLE [dbo].[tblBranchDeliverySetting] (
    [IdBranch] int NOT NULL,
    [IsEnabled] bit NOT NULL DEFAULT CAST(0 AS bit),
    [FlatFee] int NOT NULL DEFAULT 0,
    [FreeShippingThreshold] int NULL,
    [UpdatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_tblBranchDeliverySetting] PRIMARY KEY ([IdBranch]),
    CONSTRAINT [CK_tblBranchDeliverySetting_Money] CHECK (FlatFee>=0 AND (FreeShippingThreshold IS NULL OR FreeShippingThreshold>=0)),
    CONSTRAINT [FK_tblBranchDeliverySetting_tblBranch_IdBranch] FOREIGN KEY ([IdBranch]) REFERENCES [dbo].[tblBranch] ([IdBranch])
);


CREATE TABLE [dbo].[tblOrderDelivery] (
    [IdOrder] int NOT NULL,
    [IdBranch] int NOT NULL,
    [RecipientName] nvarchar(200) NOT NULL,
    [Phone] nvarchar(30) NOT NULL,
    [Address] nvarchar(1000) NOT NULL,
    [Note] nvarchar(1000) NULL,
    [Mode] tinyint NOT NULL,
    [ScheduledForUtc] datetime2 NULL,
    [PaymentChoice] tinyint NOT NULL,
    [State] tinyint NOT NULL,
    [FlatFeeSnapshot] int NOT NULL,
    [FreeShippingThresholdSnapshot] int NULL,
    [FeeBasisSnapshot] int NOT NULL,
    [CreatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
    [UpdatedAtUtc] datetime2 NULL,
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_tblOrderDelivery] PRIMARY KEY ([IdOrder]),
    CONSTRAINT [CK_tblOrderDelivery_Codes] CHECK (State IN(1,2,3,4,5,6,7) AND PaymentChoice IN(1,2)),
    CONSTRAINT [CK_tblOrderDelivery_Contact] CHECK (LEN(LTRIM(RTRIM(RecipientName)))>0 AND LEN(LTRIM(RTRIM(Phone)))>0 AND LEN(LTRIM(RTRIM(Address)))>0),
    CONSTRAINT [CK_tblOrderDelivery_Fee] CHECK (FlatFeeSnapshot>=0 AND FeeBasisSnapshot>=0 AND (FreeShippingThresholdSnapshot IS NULL OR FreeShippingThresholdSnapshot>=0)),
    CONSTRAINT [CK_tblOrderDelivery_Schedule] CHECK ((Mode=1 AND ScheduledForUtc IS NULL) OR (Mode=2 AND ScheduledForUtc IS NOT NULL)),
    CONSTRAINT [FK_tblOrderDelivery_tblBranch_IdBranch] FOREIGN KEY ([IdBranch]) REFERENCES [dbo].[tblBranch] ([IdBranch]),
    CONSTRAINT [FK_tblOrderDelivery_tblOrder_IdOrder] FOREIGN KEY ([IdOrder]) REFERENCES [dbo].[tblOrder] ([IdOrder])
);


CREATE TABLE [dbo].[tblOrderDeliveryEvent] (
    [Id] bigint NOT NULL IDENTITY,
    [IdOrder] int NOT NULL,
    [RequestKey] uniqueidentifier NOT NULL,
    [FromState] tinyint NULL,
    [ToState] tinyint NOT NULL,
    [ActorUserId] int NULL,
    [OccurredAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
    [Reason] nvarchar(500) NULL,
    CONSTRAINT [PK_tblOrderDeliveryEvent] PRIMARY KEY ([Id]),
    CONSTRAINT [CK_tblOrderDeliveryEvent_Reason] CHECK (ToState NOT IN(6,7) OR LEN(LTRIM(RTRIM(COALESCE(Reason,''))))>0),
    CONSTRAINT [CK_tblOrderDeliveryEvent_State] CHECK (ToState IN(1,2,3,4,5,6,7) AND (FromState IS NULL OR (FromState IN(1,2,3,4,5,6,7) AND FromState<>ToState))),
    CONSTRAINT [FK_tblOrderDeliveryEvent_tblOrderDelivery_IdOrder] FOREIGN KEY ([IdOrder]) REFERENCES [dbo].[tblOrderDelivery] ([IdOrder]),
    CONSTRAINT [FK_tblOrderDeliveryEvent_tblUser_ActorUserId] FOREIGN KEY ([ActorUserId]) REFERENCES [dbo].[tblUser] ([IdUser])
);


CREATE INDEX [IX_tblOrderDelivery_IdBranch_State_ScheduledForUtc] ON [dbo].[tblOrderDelivery] ([IdBranch], [State], [ScheduledForUtc]);


CREATE INDEX [IX_tblOrderDeliveryEvent_ActorUserId] ON [dbo].[tblOrderDeliveryEvent] ([ActorUserId]);


CREATE INDEX [IX_tblOrderDeliveryEvent_IdOrder_OccurredAtUtc_Id] ON [dbo].[tblOrderDeliveryEvent] ([IdOrder], [OccurredAtUtc], [Id]);


CREATE UNIQUE INDEX [IX_tblOrderDeliveryEvent_RequestKey] ON [dbo].[tblOrderDeliveryEvent] ([RequestKey]);

 EXEC(N'ALTER TABLE dbo.tblOrder WITH CHECK ADD CONSTRAINT CK_tblOrder_Delivery CHECK(OrderType IN(1,2) AND DeliveryFeeAmount>=0 AND ((OrderType=1 AND DeliveryFeeAmount=0) OR (OrderType=2 AND IdBooking IS NULL AND IdTable IS NULL)));
 ALTER TABLE dbo.tblPromotion WITH CHECK ADD CONSTRAINT CK_tblPromotion_OrderTypeScope CHECK(OrderTypeScope IN(1,2,3));
 ALTER TABLE dbo.tblOrderPromotion WITH CHECK ADD CONSTRAINT CK_tblOrderPromotion_OrderTypeScope CHECK(OrderTypeScopeSnapshot IN(1,2,3));
 ALTER TABLE dbo.tblOrderPayment DROP CONSTRAINT CK_tblOrderPayment_Money;
 ALTER TABLE dbo.tblOrderPayment WITH CHECK ADD CONSTRAINT CK_tblOrderPayment_Money CHECK(Amount>0 AND GoodsSnapshot>=0 AND DeliveryFeeSnapshot>=0 AND PromotionSnapshot>=0 AND RedeemSnapshot>=0 AND PointsSnapshot>=0 AND CAST(PromotionSnapshot AS bigint)+RedeemSnapshot<=GoodsSnapshot AND PayableSnapshot=CAST(GoodsSnapshot AS bigint)-PromotionSnapshot-RedeemSnapshot+DeliveryFeeSnapshot AND Amount<=PayableSnapshot AND Currency=''VND'');');
 SET @i=1;
 WHILE @i<=7
 BEGIN
  SELECT @table=t,@key=k,@cols=cols FROM @baseline WHERE n=@i;
  SET @sql=N'SELECT @n=COUNT_BIG(*) FROM dbo.'+QUOTENAME(@table)+N'; DECLARE @j nvarchar(max)=(SELECT '+@cols+N' FROM dbo.'+QUOTENAME(@table)+N' ORDER BY '+QUOTENAME(@key)+N' FOR JSON PATH,INCLUDE_NULL_VALUES); SET @h=HASHBYTES(''SHA2_256'',CONVERT(varbinary(max),@j));';
  EXEC sys.sp_executesql @sql,N'@n bigint OUTPUT,@h varbinary(32) OUTPUT',@n=@rows OUTPUT,@h=@hash OUTPUT;
  IF EXISTS(SELECT 1 FROM @baseline WHERE n=@i AND (rows_before<>@rows OR digest<>@hash)) THROW 51006,'Historical data fingerprint changed; rollback',1;
  SET @i+=1;
 END;
 EXEC(N'IF EXISTS(SELECT 1 FROM dbo.tblOrder WHERE OrderType<>1 OR DeliveryFeeAmount<>0)
 OR EXISTS(SELECT 1 FROM dbo.tblPromotion WHERE OrderTypeScope<>1)
 OR EXISTS(SELECT 1 FROM dbo.tblOrderPromotion WHERE OrderTypeScopeSnapshot<>1)
 OR EXISTS(SELECT 1 FROM dbo.tblOrderPayment WHERE DeliveryFeeSnapshot<>0) THROW 51007,''Legacy default mismatch'',1;');
 IF (SELECT COUNT(*) FROM sys.tables WHERE schema_id=SCHEMA_ID('dbo') AND name IN('tblBranchDeliverySetting','tblOrderDelivery','tblOrderDeliveryEvent'))<>3 THROW 51008,'Incomplete new tables',1;
 IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID('dbo.tblBranchDeliverySetting'),OBJECT_ID('dbo.tblOrderDelivery'),OBJECT_ID('dbo.tblOrderDeliveryEvent')) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)<>5 THROW 51009,'FK verification failed',1;
 IF (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID('dbo.tblBranchDeliverySetting'),OBJECT_ID('dbo.tblOrderDelivery'),OBJECT_ID('dbo.tblOrderDeliveryEvent')) AND is_disabled=0 AND is_not_trusted=0)<>7 THROW 51010,'CHECK verification failed',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID('dbo.tblBranchDeliverySetting'),OBJECT_ID('dbo.tblOrderDelivery'),OBJECT_ID('dbo.tblOrderDeliveryEvent')) AND is_primary_key=1 AND is_disabled=0)<>3 THROW 51011,'PK verification failed',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID('dbo.tblBranchDeliverySetting'),OBJECT_ID('dbo.tblOrderDelivery'),OBJECT_ID('dbo.tblOrderDeliveryEvent')) AND is_primary_key=0 AND index_id>0 AND is_disabled=0)<>4 THROW 51012,'Index verification failed',1;
 IF EXISTS(SELECT 1 FROM (VALUES('tblOrder','OrderType',48),('tblOrder','DeliveryFeeAmount',56),('tblOrderPayment','DeliveryFeeSnapshot',56),('tblPromotion','OrderTypeScope',48),('tblOrderPromotion','OrderTypeScopeSnapshot',48))v(t,c,typ)
  WHERE NOT EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID('dbo.'+v.t) AND c.name=v.c AND c.system_type_id=v.typ AND c.is_nullable=0 AND c.default_object_id<>0)) THROW 51013,'Added column/default verification failed',1;
 COMMIT TRANSACTION;
 SELECT 'COMMITTED' Result,t TableName,rows_before HistoricalRows,CONVERT(varchar(64),digest,2) PreservedSHA256 FROM @baseline ORDER BY n;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
