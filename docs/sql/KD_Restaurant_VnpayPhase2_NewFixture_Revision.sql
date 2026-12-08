-- REVISION PROPOSAL ONLY. NOT EXECUTED. No database is created by this file.
-- Exact NEW LocalDB target: KD_VnpayPhase2_Test_6a1bf55ec5ec4c9c981cc89ccf7e72b1
-- The target must already contain reviewed, synthetic User/Order/OrderPayment prerequisites.
-- Never use the Phase 1.5 fixture. No migration history or existing table/data changes.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF ISNULL(DB_NAME(),N'') COLLATE Latin1_General_100_BIN2 <> N'KD_VnpayPhase2_Test_6a1bf55ec5ec4c9c981cc89ccf7e72b1'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'') NOT LIKE N'LOCALDB#%'
 THROW 51100, 'Wrong target: exact new LocalDB fixture required', 1;
IF @@TRANCOUNT<>0 THROW 51101, 'Open transaction: stop', 1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'')<>N'ONLINE'
  THROW 51102, 'Target is not ONLINE', 1;
 IF ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'VIEW DEFINITION'),0)<>1
  THROW 51103, 'Cannot verify metadata', 1;
 IF OBJECT_ID(N'dbo.tblVnpayPayment') IS NOT NULL OR OBJECT_ID(N'dbo.tblVnpayIpnEvent') IS NOT NULL
  THROW 51104, 'Provider object already exists: no overwrite', 1;
 IF OBJECT_ID(N'dbo.tblUser',N'U') IS NULL OR OBJECT_ID(N'dbo.tblOrderPayment',N'U') IS NULL
  THROW 51105, 'Required synthetic prerequisite tables absent', 1;

 -- Built-in types, lengths and nullability of every referenced prerequisite column.
 IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblUser') AND name=N'IdUser'
    AND system_type_id=56 AND user_type_id=system_type_id AND max_length=4 AND is_nullable=0 AND is_computed=0)
 OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblOrderPayment') AND name=N'Id'
    AND system_type_id=36 AND user_type_id=system_type_id AND max_length=16 AND is_nullable=0 AND is_computed=0)
 OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblOrderPayment') AND name=N'IdOrder'
    AND system_type_id=56 AND user_type_id=system_type_id AND max_length=4 AND is_nullable=0 AND is_computed=0)
  THROW 51106, 'Prerequisite column type/nullability mismatch', 1;

 -- User key: an enabled, unfiltered PK/UQ on exactly IdUser, ordinal 1.
 IF NOT EXISTS(
  SELECT 1 FROM sys.key_constraints k JOIN sys.indexes i ON i.object_id=k.parent_object_id AND i.index_id=k.unique_index_id
  WHERE k.parent_object_id=OBJECT_ID(N'dbo.tblUser') AND k.type IN('PK','UQ')
   AND i.is_unique=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
   AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=1
   AND EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
      WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND ic.is_descending_key=0 AND c.name=N'IdUser'))
  THROW 51107, 'User PK/unique constraint must contain exactly IdUser', 1;

 -- Ledger composite alternate key: exact name, UQ, enabled, Id then IdOrder.
 IF NOT EXISTS(
  SELECT 1 FROM sys.key_constraints k JOIN sys.indexes i ON i.object_id=k.parent_object_id AND i.index_id=k.unique_index_id
  WHERE k.parent_object_id=OBJECT_ID(N'dbo.tblOrderPayment') AND k.name=N'AK_tblOrderPayment_Id_IdOrder' AND k.type='UQ'
   AND i.is_unique=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
   AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal>0)=2
   AND EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
      WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1 AND ic.is_descending_key=0 AND c.name=N'Id')
   AND EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
      WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=2 AND ic.is_descending_key=0 AND c.name=N'IdOrder'))
  THROW 51108, 'Ledger alternate key shape mismatch', 1;

 -- Reject schema-level constraint-name conflicts before attempting CREATE.
 IF EXISTS(SELECT 1 FROM sys.objects WHERE schema_id=SCHEMA_ID(N'dbo') AND name IN(
  N'PK_tblVnpayPayment',N'PK_tblVnpayIpnEvent',N'CK_tblVnpayPayment_Money',N'CK_tblVnpayPayment_State',
  N'CK_tblVnpayPayment_Success',N'CK_tblVnpayIpnEvent_Amount',N'FK_tblVnpayPayment_tblOrderPayment_OrderPaymentId_IdOrder',
  N'FK_tblVnpayPayment_tblUser_CustomerUserId',N'FK_tblVnpayIpnEvent_tblVnpayPayment_VnpayPaymentId'))
  THROW 51109, 'Constraint name conflict', 1;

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


 -- Exact post-create column contract, no extra/missing columns.
 DECLARE @Provider int=OBJECT_ID(N'dbo.tblVnpayPayment',N'U'), @Events int=OBJECT_ID(N'dbo.tblVnpayIpnEvent',N'U');
 IF @Provider IS NULL OR @Events IS NULL THROW 51110, 'Post-create objects missing', 1;
 DECLARE @Mismatch int;
 ;WITH Expected(TableName,ColumnName,TypeName,MaxLength,ScaleValue,IsNullable) AS (
 SELECT * FROM (VALUES
 (N'tblVnpayPayment',N'Id',N'uniqueidentifier',16,0,0),
 (N'tblVnpayPayment',N'OrderPaymentId',N'uniqueidentifier',16,0,0),
 (N'tblVnpayPayment',N'IdOrder',N'int',4,0,0),
 (N'tblVnpayPayment',N'CustomerUserId',N'int',4,0,0),
 (N'tblVnpayPayment',N'TxnRef',N'nvarchar',64,0,0),
 (N'tblVnpayPayment',N'TmnCode',N'nvarchar',16,0,0),
 (N'tblVnpayPayment',N'Environment',N'nvarchar',20,0,0),
 (N'tblVnpayPayment',N'OrderInfo',N'nvarchar',510,0,0),
 (N'tblVnpayPayment',N'TransactionNo',N'nvarchar',40,0,1),
 (N'tblVnpayPayment',N'Amount',N'int',4,0,0),
 (N'tblVnpayPayment',N'Currency',N'char',3,0,0),
 (N'tblVnpayPayment',N'State',N'tinyint',1,0,0),
 (N'tblVnpayPayment',N'CreatedAtUtc',N'datetime2',8,7,0),
 (N'tblVnpayPayment',N'ExpiresAtUtc',N'datetime2',8,7,0),
 (N'tblVnpayPayment',N'ConfirmedAtUtc',N'datetime2',8,7,1),
 (N'tblVnpayPayment',N'IpnReceivedAtUtc',N'datetime2',8,7,1),
 (N'tblVnpayPayment',N'ResponseCode',N'char',2,0,1),
 (N'tblVnpayPayment',N'TransactionStatus',N'char',2,0,1),
 (N'tblVnpayPayment',N'ReviewReason',N'nvarchar',200,0,1),
 (N'tblVnpayPayment',N'RowVersion',N'timestamp',8,0,0),
 (N'tblVnpayIpnEvent',N'Id',N'uniqueidentifier',16,0,0),
 (N'tblVnpayIpnEvent',N'VnpayPaymentId',N'uniqueidentifier',16,0,0),
 (N'tblVnpayIpnEvent',N'Fingerprint',N'char',64,0,0),
 (N'tblVnpayIpnEvent',N'AmountMinor',N'bigint',8,0,0),
 (N'tblVnpayIpnEvent',N'TransactionNo',N'nvarchar',40,0,1),
 (N'tblVnpayIpnEvent',N'ResponseCode',N'char',2,0,0),
 (N'tblVnpayIpnEvent',N'TransactionStatus',N'char',2,0,0),
 (N'tblVnpayIpnEvent',N'ReceivedAtUtc',N'datetime2',8,7,0),
 (N'tblVnpayIpnEvent',N'Outcome',N'nvarchar',200,0,0)
 ) v(TableName,ColumnName,TypeName,MaxLength,ScaleValue,IsNullable)),
 Actual AS (
 SELECT OBJECT_NAME(c.object_id) TableName,c.name ColumnName,TYPE_NAME(c.system_type_id) TypeName,c.max_length MaxLength,c.scale ScaleValue,c.is_nullable IsNullable,
  c.is_identity,c.is_computed,c.default_object_id,c.user_type_id,c.system_type_id
 FROM sys.columns c WHERE c.object_id IN(@Provider,@Events))
 SELECT @Mismatch=COUNT(*) FROM Expected FULL JOIN Actual ON Expected.TableName=Actual.TableName AND Expected.ColumnName=Actual.ColumnName
 WHERE Expected.ColumnName IS NULL OR Actual.ColumnName IS NULL OR Expected.TypeName<>Actual.TypeName
  OR Expected.MaxLength<>Actual.MaxLength OR Expected.ScaleValue<>Actual.ScaleValue OR Expected.IsNullable<>Actual.IsNullable
  OR Actual.is_identity<>0 OR Actual.is_computed<>0 OR Actual.default_object_id<>0 OR Actual.user_type_id<>Actual.system_type_id;
 IF @Mismatch<>0 THROW 51111, 'Column contract mismatch', 1;

 -- Two exact PK and seven exact secondary indexes. All keys ASC, no INCLUDE.
 IF (SELECT COUNT(*) FROM sys.key_constraints WHERE parent_object_id IN(@Provider,@Events) AND type='PK')<>2
 OR (SELECT COUNT(*) FROM sys.key_constraints WHERE parent_object_id IN(@Provider,@Events))<>2
 OR (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(@Provider,@Events) AND index_id>0 AND is_primary_key=0)<>7
  THROW 51112, 'PK/secondary index cardinality mismatch', 1;
 ;WITH Expected(TableName,IndexName,IsUnique,IsPrimaryKey,Ordinal,ColumnName,FilterValue) AS (
 SELECT * FROM (VALUES
 (N'tblVnpayPayment',N'PK_tblVnpayPayment',1,1,1,N'Id',NULL),
 (N'tblVnpayIpnEvent',N'PK_tblVnpayIpnEvent',1,1,1,N'Id',NULL),
 (N'tblVnpayIpnEvent',N'IX_tblVnpayIpnEvent_VnpayPaymentId_Fingerprint',1,0,1,N'VnpayPaymentId',NULL),
 (N'tblVnpayIpnEvent',N'IX_tblVnpayIpnEvent_VnpayPaymentId_Fingerprint',1,0,2,N'Fingerprint',NULL),
 (N'tblVnpayPayment',N'IX_tblVnpayPayment_CustomerUserId',0,0,1,N'CustomerUserId',NULL),
 (N'tblVnpayPayment',N'IX_tblVnpayPayment_Environment_TmnCode_TransactionNo',1,0,1,N'Environment',N'TransactionNoISNOTNULL'),
 (N'tblVnpayPayment',N'IX_tblVnpayPayment_Environment_TmnCode_TransactionNo',1,0,2,N'TmnCode',N'TransactionNoISNOTNULL'),
 (N'tblVnpayPayment',N'IX_tblVnpayPayment_Environment_TmnCode_TransactionNo',1,0,3,N'TransactionNo',N'TransactionNoISNOTNULL'),
 (N'tblVnpayPayment',N'IX_tblVnpayPayment_IdOrder_State',0,0,1,N'IdOrder',NULL),
 (N'tblVnpayPayment',N'IX_tblVnpayPayment_IdOrder_State',0,0,2,N'State',NULL),
 (N'tblVnpayPayment',N'IX_tblVnpayPayment_OrderPaymentId',1,0,1,N'OrderPaymentId',NULL),
 (N'tblVnpayPayment',N'IX_tblVnpayPayment_OrderPaymentId_IdOrder',0,0,1,N'OrderPaymentId',NULL),
 (N'tblVnpayPayment',N'IX_tblVnpayPayment_OrderPaymentId_IdOrder',0,0,2,N'IdOrder',NULL),
 (N'tblVnpayPayment',N'IX_tblVnpayPayment_TxnRef',1,0,1,N'TxnRef',NULL)
 ) v(TableName,IndexName,IsUnique,IsPrimaryKey,Ordinal,ColumnName,FilterValue)),
 Actual AS (
 SELECT OBJECT_NAME(i.object_id) TableName,i.name IndexName,i.is_unique IsUnique,i.is_primary_key IsPrimaryKey,
  ic.key_ordinal Ordinal,c.name ColumnName,REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(i.filter_definition,N' ',N''),NCHAR(9),N''),NCHAR(10),N''),NCHAR(13),N''),N'[',N''),N']',N''),N'(',N''),N')',N'') FilterValue,
  i.is_disabled,i.is_hypothetical,i.type IndexType,i.is_unique_constraint,ic.is_descending_key,ic.is_included_column
 FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
 JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
 WHERE i.object_id IN(@Provider,@Events) AND i.index_id>0)
 SELECT @Mismatch=COUNT(*) FROM Expected FULL JOIN Actual ON Expected.TableName=Actual.TableName AND Expected.IndexName=Actual.IndexName AND Expected.Ordinal=Actual.Ordinal
 WHERE Expected.IndexName IS NULL OR Actual.IndexName IS NULL OR Expected.IsUnique<>Actual.IsUnique OR Expected.IsPrimaryKey<>Actual.IsPrimaryKey
  OR Expected.ColumnName<>Actual.ColumnName OR ISNULL(Expected.FilterValue,N'') COLLATE Latin1_General_100_BIN2<>ISNULL(Actual.FilterValue,N'') COLLATE Latin1_General_100_BIN2
  OR Actual.is_disabled<>0 OR Actual.is_hypothetical<>0 OR Actual.is_unique_constraint<>0
  OR Actual.IndexType<>CASE WHEN Expected.IsPrimaryKey=1 THEN 1 ELSE 2 END OR Actual.is_descending_key<>0 OR Actual.is_included_column<>0;
 IF @Mismatch<>0 THROW 51113, 'PK/index name, key order, UNIQUE or FILTER mismatch', 1;

 -- Exact FK identity, schema, column order, trusted/enabled and NO ACTION both ways.
 IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(@Provider,@Events))<>3
  THROW 51114, 'Foreign key count mismatch', 1;
 ;WITH Expected(TableName,FkName,ReferencedTable,Ordinal,ColumnName,ReferencedColumn) AS (
 SELECT * FROM (VALUES
 (N'tblVnpayPayment',N'FK_tblVnpayPayment_tblOrderPayment_OrderPaymentId_IdOrder',N'tblOrderPayment',1,N'OrderPaymentId',N'Id'),
 (N'tblVnpayPayment',N'FK_tblVnpayPayment_tblOrderPayment_OrderPaymentId_IdOrder',N'tblOrderPayment',2,N'IdOrder',N'IdOrder'),
 (N'tblVnpayPayment',N'FK_tblVnpayPayment_tblUser_CustomerUserId',N'tblUser',1,N'CustomerUserId',N'IdUser'),
 (N'tblVnpayIpnEvent',N'FK_tblVnpayIpnEvent_tblVnpayPayment_VnpayPaymentId',N'tblVnpayPayment',1,N'VnpayPaymentId',N'Id')
 ) v(TableName,FkName,ReferencedTable,Ordinal,ColumnName,ReferencedColumn)),
 Actual AS (
 SELECT OBJECT_NAME(f.parent_object_id) TableName,f.name FkName,OBJECT_SCHEMA_NAME(f.referenced_object_id) ReferencedSchema,
  OBJECT_NAME(f.referenced_object_id) ReferencedTable,k.constraint_column_id Ordinal,
  COL_NAME(f.parent_object_id,k.parent_column_id) ColumnName,COL_NAME(f.referenced_object_id,k.referenced_column_id) ReferencedColumn,
  f.is_disabled,f.is_not_trusted,f.is_not_for_replication,f.delete_referential_action,f.update_referential_action
 FROM sys.foreign_keys f JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
 WHERE f.parent_object_id IN(@Provider,@Events))
 SELECT @Mismatch=COUNT(*) FROM Expected FULL JOIN Actual ON Expected.TableName=Actual.TableName AND Expected.FkName=Actual.FkName AND Expected.Ordinal=Actual.Ordinal
 WHERE Expected.FkName IS NULL OR Actual.FkName IS NULL OR Actual.ReferencedSchema<>N'dbo' OR Expected.ReferencedTable<>Actual.ReferencedTable
  OR Expected.ColumnName<>Actual.ColumnName OR Expected.ReferencedColumn<>Actual.ReferencedColumn
  OR Actual.is_disabled<>0 OR Actual.is_not_trusted<>0 OR Actual.is_not_for_replication<>0 OR Actual.delete_referential_action<>0 OR Actual.update_referential_action<>0;
 IF @Mismatch<>0 THROW 51115, 'Foreign key mapping/action mismatch', 1;

 -- Compare all four CHECK definitions, not only their names or count.
 IF (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(@Provider,@Events))<>4
  THROW 51116, 'CHECK count mismatch', 1;
 ;WITH Expected(TableName,CheckName,DefinitionValue) AS (
 SELECT * FROM (VALUES
 (N'tblVnpayPayment',N'CK_tblVnpayPayment_Money',N'Amount>0ANDCurrency=''VND'''),
 (N'tblVnpayPayment',N'CK_tblVnpayPayment_State',N'StateIN0,1,2,3,4,5ANDExpiresAtUtc>CreatedAtUtcANDEnvironmentIN''Sandbox'',''Production'''),
 (N'tblVnpayPayment',N'CK_tblVnpayPayment_Success',N'State=2ANDConfirmedAtUtcISNOTNULLANDIpnReceivedAtUtcISNOTNULLANDTransactionNoISNOTNULLANDResponseCodeISNOTNULLANDTransactionStatusISNOTNULLANDResponseCode=''00''ANDTransactionStatus=''00''ORState<>2ANDConfirmedAtUtcISNULL'),
 (N'tblVnpayIpnEvent',N'CK_tblVnpayIpnEvent_Amount',N'AmountMinor>=0')
 ) v(TableName,CheckName,DefinitionValue)),
 Actual AS (
 -- Normalize formatting and the two known IN-list expansions only.
 SELECT OBJECT_NAME(parent_object_id) TableName,name CheckName,REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(definition,N' ',N''),NCHAR(9),N''),NCHAR(10),N''),NCHAR(13),N''),N'[',N''),N']',N''),N'(',N''),N')',N''),N'State=0ORState=1ORState=2ORState=3ORState=4ORState=5',N'StateIN0,1,2,3,4,5'),N'State=5ORState=4ORState=3ORState=2ORState=1ORState=0',N'StateIN0,1,2,3,4,5'),N'Environment=''Sandbox''OREnvironment=''Production''',N'EnvironmentIN''Sandbox'',''Production'''),N'Environment=''Production''OREnvironment=''Sandbox''',N'EnvironmentIN''Sandbox'',''Production''') DefinitionValue,
  is_disabled,is_not_trusted,is_not_for_replication
 FROM sys.check_constraints WHERE parent_object_id IN(@Provider,@Events))
 SELECT @Mismatch=COUNT(*) FROM Expected FULL JOIN Actual ON Expected.TableName=Actual.TableName AND Expected.CheckName=Actual.CheckName
 WHERE Expected.CheckName IS NULL OR Actual.CheckName IS NULL OR Expected.DefinitionValue COLLATE Latin1_General_100_BIN2<>Actual.DefinitionValue COLLATE Latin1_General_100_BIN2
  OR Actual.is_disabled<>0 OR Actual.is_not_trusted<>0 OR Actual.is_not_for_replication<>0;
 IF @Mismatch<>0 THROW 51117, 'CHECK definition/trust mismatch', 1;
 COMMIT TRANSACTION;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
