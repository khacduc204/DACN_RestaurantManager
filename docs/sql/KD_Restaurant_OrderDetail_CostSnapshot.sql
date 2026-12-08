-- Approved target: KHACDUC204\SQLEXPRESS / KD_Restaurant / dbo.tblOrder_detail.
-- Run only after a fresh full COPY_ONLY/CHECKSUM backup and VERIFYONLY WITH CHECKSUM.
-- PriceCost is SQL int (precision 10, scale 0): decimal(10,0) preserves its full range.
-- UTC columns use datetime2(7); no default, backfill, or historical data writes.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 10000;

IF ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),N'') COLLATE Latin1_General_100_BIN2 <> N'KHACDUC204\SQLEXPRESS'
 OR ISNULL(DB_NAME(),N'') COLLATE Latin1_General_100_BIN2 <> N'KD_Restaurant'
 OR ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'') <> N'ONLINE'
 OR ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability')),N'') <> N'READ_WRITE'
 OR @@TRANCOUNT <> 0
    THROW 51601,N'Wrong target, database state, or open transaction.',1;

DECLARE @detail int=OBJECT_ID(N'dbo.tblOrder_detail',N'U'), @addedCost bit=0, @addedTime bit=0;
DECLARE @before nvarchar(max), @after nvarchar(max), @schemaBefore nvarchar(max), @schemaAfter nvarchar(max);
DECLARE @rows bigint, @lock bigint, @nullViolations bigint, @columnsBefore int;
DECLARE @proofSql nvarchar(max)=N'
SELECT @result=(SELECT
 (SELECT COUNT_BIG(*) FROM dbo.tblOrder_detail) DetailRows,
 CONVERT(varchar(64),HASHBYTES(''SHA2_256'',(SELECT Id,IdOrder,IdMenuItem,IdCombo,Quantity,PriceSale,Amount,OriginalPrice FROM dbo.tblOrder_detail ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2) DetailHash,
 (SELECT COUNT_BIG(*) FROM dbo.tblOrder) OrderRows,
 CONVERT(varchar(64),HASHBYTES(''SHA2_256'',(SELECT * FROM dbo.tblOrder ORDER BY IdOrder FOR JSON PATH,INCLUDE_NULL_VALUES)),2) OrderHash,
 (SELECT COUNT_BIG(*) FROM dbo.tblMomoPayment) PaymentRows,
 CONVERT(varchar(64),HASHBYTES(''SHA2_256'',(SELECT * FROM dbo.tblMomoPayment ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2) PaymentHash,
 (SELECT COUNT_BIG(*) FROM dbo.tblBooking) BookingRows,
 CONVERT(varchar(64),HASHBYTES(''SHA2_256'',(SELECT * FROM dbo.tblBooking ORDER BY IdBooking FOR JSON PATH,INCLUDE_NULL_VALUES)),2) BookingHash,
 CONVERT(varchar(64),HASHBYTES(''SHA2_256'',(SELECT * FROM dbo.__EFMigrationsHistory ORDER BY MigrationId FOR JSON PATH,INCLUDE_NULL_VALUES)),2) MigrationHistoryHash
 FOR JSON PATH,WITHOUT_ARRAY_WRAPPER,INCLUDE_NULL_VALUES);';
DECLARE @schemaSql nvarchar(max)=N'
SELECT @result=(SELECT
 (SELECT c.object_id,c.column_id,c.name,c.system_type_id,c.user_type_id,c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,c.is_computed,c.default_object_id,c.collation_name,c.generated_always_type
 FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id WHERE t.is_ms_shipped=0 AND NOT(c.object_id=OBJECT_ID(N''dbo.tblOrder_detail'') AND c.name IN(N''UnitCostSnapshot'',N''CostSnapshotAtUtc'')) ORDER BY c.object_id,c.column_id FOR JSON PATH,INCLUDE_NULL_VALUES) ColumnsJson,
 (SELECT i.object_id,i.index_id,i.name,i.type,i.is_unique,i.is_primary_key,i.is_unique_constraint,i.is_disabled,i.has_filter,i.filter_definition,i.fill_factor,i.data_space_id FROM sys.indexes i JOIN sys.tables t ON t.object_id=i.object_id WHERE t.is_ms_shipped=0 ORDER BY i.object_id,i.index_id FOR JSON PATH,INCLUDE_NULL_VALUES) IndexesJson,
 (SELECT k.* FROM sys.index_columns k JOIN sys.tables t ON t.object_id=k.object_id WHERE t.is_ms_shipped=0 ORDER BY k.object_id,k.index_id,k.index_column_id FOR JSON PATH,INCLUDE_NULL_VALUES) IndexColumnsJson,
 (SELECT f.object_id,f.name,f.parent_object_id,f.referenced_object_id,f.key_index_id,f.is_disabled,f.is_not_trusted,f.delete_referential_action,f.update_referential_action FROM sys.foreign_keys f ORDER BY f.object_id FOR JSON PATH,INCLUDE_NULL_VALUES) ForeignKeysJson,
 (SELECT * FROM sys.foreign_key_columns ORDER BY constraint_object_id,constraint_column_id FOR JSON PATH,INCLUDE_NULL_VALUES) ForeignKeyColumnsJson,
 (SELECT object_id,name,parent_object_id,unique_index_id,type FROM sys.key_constraints ORDER BY object_id FOR JSON PATH,INCLUDE_NULL_VALUES) KeysJson,
 (SELECT object_id,name,parent_object_id,parent_column_id,definition FROM sys.default_constraints ORDER BY object_id FOR JSON PATH,INCLUDE_NULL_VALUES) DefaultsJson,
 (SELECT object_id,name,parent_object_id,parent_column_id,definition,is_disabled,is_not_trusted FROM sys.check_constraints ORDER BY object_id FOR JSON PATH,INCLUDE_NULL_VALUES) ChecksJson,
 (SELECT object_id,schema_id,name FROM sys.tables WHERE is_ms_shipped=0 ORDER BY object_id FOR JSON PATH,INCLUDE_NULL_VALUES) TablesJson
 FOR JSON PATH,WITHOUT_ARRAY_WRAPPER,INCLUDE_NULL_VALUES);';

BEGIN TRY
    BEGIN TRANSACTION;
    IF @detail IS NULL OR OBJECT_ID(N'dbo.tblMenuItem',N'U') IS NULL
       OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblMenuItem') AND name=N'PriceCost' AND system_type_id=56 AND user_type_id=56 AND precision=10 AND scale=0)
       OR EXISTS(SELECT 1 FROM sys.triggers WHERE parent_class=0 AND is_disabled=0)
        THROW 51602,N'Table/cost type mismatch or enabled database DDL trigger; stop.',1;
    IF EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@detail AND name NOT IN(N'Id',N'IdOrder',N'IdMenuItem',N'IdCombo',N'Quantity',N'PriceSale',N'Amount',N'OriginalPrice',N'UnitCostSnapshot',N'CostSnapshotAtUtc'))
       OR (SELECT COUNT(*) FROM sys.columns WHERE object_id=@detail AND name IN(N'Id',N'IdOrder',N'IdMenuItem',N'IdCombo',N'Quantity',N'PriceSale',N'Amount',N'OriginalPrice'))<>8
        THROW 51603,N'Unexpected existing OrderDetail schema; no changes allowed.',1;
    IF EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@detail AND name=N'UnitCostSnapshot' AND
       (system_type_id<>106 OR user_type_id<>106 OR precision<>10 OR scale<>0 OR is_nullable<>1 OR default_object_id<>0 OR is_computed<>0 OR is_identity<>0))
       OR EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@detail AND name=N'CostSnapshotAtUtc' AND
       (system_type_id<>42 OR user_type_id<>42 OR scale<>7 OR is_nullable<>1 OR default_object_id<>0 OR is_computed<>0 OR is_identity<>0))
        THROW 51604,N'Existing cost snapshot columns have a different definition.',1;

    -- Hold shared table locks until COMMIT: concurrent business writes cannot invalidate proofs.
    SELECT @lock=COUNT_BIG(*) FROM dbo.tblBooking WITH(TABLOCK,HOLDLOCK);
    SELECT @lock=COUNT_BIG(*) FROM dbo.tblOrder WITH(TABLOCK,HOLDLOCK);
    SELECT @rows=COUNT_BIG(*) FROM dbo.tblOrder_detail WITH(TABLOCK,HOLDLOCK);
    SELECT @lock=COUNT_BIG(*) FROM dbo.tblMomoPayment WITH(TABLOCK,HOLDLOCK);
    SELECT @lock=COUNT_BIG(*) FROM dbo.__EFMigrationsHistory WITH(TABLOCK,HOLDLOCK);
    SELECT @columnsBefore=COUNT(*) FROM sys.columns WHERE object_id=@detail;
    EXEC sys.sp_executesql @proofSql,N'@result nvarchar(max) OUTPUT',@result=@before OUTPUT;
    EXEC sys.sp_executesql @schemaSql,N'@result nvarchar(max) OUTPUT',@result=@schemaBefore OUTPUT;

    IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@detail AND name=N'UnitCostSnapshot')
    BEGIN
        ALTER TABLE [dbo].[tblOrder_detail] ADD [UnitCostSnapshot] decimal(10,0) NULL;
        SET @addedCost=1;
    END;
    IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@detail AND name=N'CostSnapshotAtUtc')
    BEGIN
        ALTER TABLE [dbo].[tblOrder_detail] ADD [CostSnapshotAtUtc] datetime2(7) NULL;
        SET @addedTime=1;
    END;

    IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@detail AND name=N'UnitCostSnapshot' AND system_type_id=106 AND user_type_id=106 AND precision=10 AND scale=0 AND is_nullable=1 AND default_object_id=0 AND is_computed=0 AND is_identity=0)
       OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@detail AND name=N'CostSnapshotAtUtc' AND system_type_id=42 AND user_type_id=42 AND scale=7 AND is_nullable=1 AND default_object_id=0 AND is_computed=0 AND is_identity=0)
       OR (SELECT COUNT(*) FROM sys.columns WHERE object_id=@detail)<>@columnsBefore+CONVERT(int,@addedCost)+CONVERT(int,@addedTime)
        THROW 51605,N'Postflight column metadata mismatch.',1;
    EXEC sys.sp_executesql N'SELECT @n=COUNT_BIG(*) FROM dbo.tblOrder_detail WHERE (@cost=1 AND UnitCostSnapshot IS NOT NULL) OR (@stamp=1 AND CostSnapshotAtUtc IS NOT NULL);',
        N'@cost bit,@stamp bit,@n bigint OUTPUT',@cost=@addedCost,@stamp=@addedTime,@n=@nullViolations OUTPUT;
    IF @nullViolations<>0 THROW 51606,N'Historical rows received non-NULL values in new columns.',1;
    EXEC sys.sp_executesql @proofSql,N'@result nvarchar(max) OUTPUT',@result=@after OUTPUT;
    EXEC sys.sp_executesql @schemaSql,N'@result nvarchar(max) OUTPUT',@result=@schemaAfter OUTPUT;
    IF @before COLLATE Latin1_General_100_BIN2<>@after COLLATE Latin1_General_100_BIN2
       OR @schemaBefore COLLATE Latin1_General_100_BIN2<>@schemaAfter COLLATE Latin1_General_100_BIN2
        THROW 51607,N'Protected data/history/schema changed; rolling back.',1;
    IF DATABASEPROPERTYEX(DB_NAME(),'Status')<>N'ONLINE' THROW 51608,N'Database is not ONLINE.',1;
    COMMIT TRANSACTION;
    SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) ServerName,DB_NAME() DatabaseName,
        @addedCost UnitCostColumnAdded,@addedTime TimestampColumnAdded,@rows DetailRows,
        @before BeforeProofJson,@after AfterProofJson,
        CONVERT(varchar(64),HASHBYTES('SHA2_256',@schemaBefore),2) ProtectedSchemaBeforeHash,
        CONVERT(varchar(64),HASHBYTES('SHA2_256',@schemaAfter),2) ProtectedSchemaAfterHash,
        SYSUTCDATETIME() CompletedAtUtc;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
