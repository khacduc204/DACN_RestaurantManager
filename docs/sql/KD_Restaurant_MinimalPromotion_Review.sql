/* REVIEW ONLY: execute only after separate approval.
   Target: KHACDUC204\SQLEXPRESS / KD_Restaurant.
   Select KD_Restaurant in the client; this script never switches databases.
   Run the entire file as ONE batch, on a dedicated connection with no open transaction.
   Existing target objects cause an error; this is deliberately not a skip-existing script.
   Scope: seven nullable columns, four new tables, their constraints/indexes.
   No BookingCancellation, history writes, backfill, ALTER COLUMN, DROP, or data writes.
   IsPristineDraft is CLR bool?: NULL preserves unknown historical provenance.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
SET LOCK_TIMEOUT 15000;

-- Do not roll back a transaction owned by the caller.
IF @@TRANCOUNT <> 0
    THROW 51000, N'Use a dedicated connection with no open transaction.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    IF DB_NAME() <> N'KD_Restaurant'
        THROW 51001, N'Wrong database. Select KD_Restaurant; do not use a backup/test database.', 1;
    IF ISNULL(CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')), N'') <> N'KHACDUC204\SQLEXPRESS'
        THROW 51002, N'Wrong SQL Server instance.', 1;
    IF NOT EXISTS (
        SELECT 1 FROM sys.databases
        WHERE database_id = DB_ID() AND state_desc = N'ONLINE'
          AND is_read_only = 0 AND source_database_id IS NULL
    )
        THROW 51003, N'Target must be an ONLINE, writable database, not a database snapshot.', 1;
    IF ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION'), 0) <> 1
       OR ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CREATE TABLE'), 0) <> 1
       OR ISNULL(HAS_PERMS_BY_NAME(N'dbo', 'SCHEMA', 'ALTER'), 0) <> 1
        THROW 51004, N'VIEW DEFINITION, CREATE TABLE and ALTER on schema dbo are required.', 1;
    IF NOT EXISTS (SELECT 1 FROM sys.fn_helpcollations() WHERE name = N'Latin1_General_100_CI_AS')
        THROW 51005, N'Required promotion code collation is unavailable.', 1;

    -- Validate each existing parent table and its single-column int PK.
    IF EXISTS (
        SELECT 1
        FROM (VALUES
            (N'tblBooking', N'IdBooking'), (N'tblOrder', N'IdOrder'),
            (N'tblBranch', N'IdBranch'), (N'tblUser', N'IdUser')
        ) AS expected(TableName, KeyColumn)
        WHERE NOT EXISTS (
            SELECT 1
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.columns AS c ON c.object_id = t.object_id AND c.name = expected.KeyColumn
            JOIN sys.index_columns AS ic ON ic.object_id = t.object_id
                AND ic.column_id = c.column_id AND ic.key_ordinal = 1
            JOIN sys.indexes AS i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
            WHERE s.name = N'dbo' AND t.name = expected.TableName
              AND t.is_memory_optimized = 0 AND t.temporal_type = 0
              AND c.system_type_id = 56 AND c.user_type_id = 56
              AND c.is_nullable = 0 AND c.is_computed = 0
              AND i.is_primary_key = 1 AND i.is_unique = 1 AND i.is_disabled = 0
              AND (SELECT COUNT(*) FROM sys.index_columns AS keys
                   WHERE keys.object_id = i.object_id AND keys.index_id = i.index_id
                     AND keys.key_ordinal > 0) = 1
        )
    )
        THROW 51006, N'Parent table/PK mismatch. Expected dbo tables with a single int NOT NULL primary key.', 1;
    IF ISNULL(HAS_PERMS_BY_NAME(N'dbo.tblOrder', 'OBJECT', 'REFERENCES'), 0) <> 1
       OR ISNULL(HAS_PERMS_BY_NAME(N'dbo.tblBranch', 'OBJECT', 'REFERENCES'), 0) <> 1
       OR ISNULL(HAS_PERMS_BY_NAME(N'dbo.tblUser', 'OBJECT', 'REFERENCES'), 0) <> 1
        THROW 51007, N'REFERENCES permission is required on the three parent tables.', 1;

    -- A pre-existing table, view or synonym under any of these dbo names aborts the run.
    IF EXISTS (
        SELECT 1 FROM sys.objects AS o
        WHERE o.schema_id = SCHEMA_ID(N'dbo')
          AND o.name IN (N'tblMomoPayment', N'tblPromotion', N'tblPromotionBranch', N'tblOrderPromotion')
    )
        THROW 51008, N'A target object already exists. Stop and inspect; no object will be reused or overwritten.', 1;

    IF EXISTS (
        SELECT 1
        FROM (VALUES
            (N'tblBooking', N'ServiceStartedAtUtc'), (N'tblBooking', N'ServiceEndedAtUtc'),
            (N'tblBooking', N'FinishedByUserId'), (N'tblOrder', N'IsPristineDraft'),
            (N'tblOrder', N'VoidedAtUtc'), (N'tblOrder', N'VoidedByUserId'),
            (N'tblOrder', N'VoidReason')
        ) AS expected(TableName, ColumnName)
        JOIN sys.tables AS t ON t.name = expected.TableName AND t.schema_id = SCHEMA_ID(N'dbo')
        JOIN sys.columns AS c ON c.object_id = t.object_id AND c.name = expected.ColumnName
    )
        THROW 51009, N'At least one target column already exists. Stop and inspect; no existing column will be altered.', 1;

    -- Check every named PK/FK/CHECK in the new DDL, including the FK on the existing Booking table.
    IF EXISTS (
        SELECT 1 FROM sys.objects
        WHERE schema_id = SCHEMA_ID(N'dbo') AND name IN (
                N'CK_tblOrderPromotion_Code',
                N'CK_tblOrderPromotion_ConfirmedAt',
                N'CK_tblOrderPromotion_Discount',
                N'CK_tblOrderPromotion_DiscountAmount',
                N'CK_tblOrderPromotion_EligibleAmount',
                N'CK_tblOrderPromotion_MaxDiscountAmount',
                N'CK_tblOrderPromotion_Name',
                N'CK_tblOrderPromotion_QuotePeriod',
                N'CK_tblPromotion_Code',
                N'CK_tblPromotion_Discount',
                N'CK_tblPromotion_MaxDiscountAmount',
                N'CK_tblPromotion_MinOrderAmount',
                N'CK_tblPromotion_Name',
                N'CK_tblPromotion_Period',
                N'FK_tblBooking_tblUser_FinishedByUserId',
                N'FK_tblMomoPayment_tblOrder_IdOrder',
                N'FK_tblOrderPromotion_tblBranch_IdBranchSnapshot',
                N'FK_tblOrderPromotion_tblOrder_IdOrder',
                N'FK_tblOrderPromotion_tblPromotion_IdPromotion',
                N'FK_tblPromotionBranch_tblBranch_IdBranch',
                N'FK_tblPromotionBranch_tblPromotion_IdPromotion',
                N'PK_tblMomoPayment',
                N'PK_tblOrderPromotion',
                N'PK_tblPromotion',
                N'PK_tblPromotionBranch'
        )
    )
        THROW 51010, N'A planned constraint name already exists. Stop and inspect.', 1;

    IF EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE object_id = OBJECT_ID(N'dbo.tblBooking', N'U')
          AND name = N'IX_tblBooking_FinishedByUserId'
    )
        THROW 51011, N'Target Booking index name already exists.', 1;

    -- Lower scope makes DDL compilation errors catchable by the outer TRY/CATCH.
    EXEC sys.sp_executesql N'
    ALTER TABLE [dbo].[tblBooking] ADD
        [ServiceStartedAtUtc] datetime2(7) NULL,
        [ServiceEndedAtUtc] datetime2(7) NULL,
        [FinishedByUserId] int NULL;

    ALTER TABLE [dbo].[tblOrder] ADD
        [IsPristineDraft] bit NULL,
        [VoidedAtUtc] datetime2(7) NULL,
        [VoidedByUserId] int NULL,
        [VoidReason] nvarchar(500) NULL;

    -- Compile references to the newly added column at a lower execution scope.
    -- Outer TRY/CATCH also catches errors compiling these two statements.
    EXEC sys.sp_executesql N''
        ALTER TABLE [dbo].[tblBooking] WITH CHECK
        ADD CONSTRAINT [FK_tblBooking_tblUser_FinishedByUserId]
        FOREIGN KEY ([FinishedByUserId]) REFERENCES [dbo].[tblUser] ([IdUser])
        ON DELETE NO ACTION;
        CREATE INDEX [IX_tblBooking_FinishedByUserId]
        ON [dbo].[tblBooking] ([FinishedByUserId]);'';

    CREATE TABLE [dbo].[tblMomoPayment] (
        [Id] bigint NOT NULL IDENTITY(1,1),
        [IdOrder] int NOT NULL,
        [PartnerCode] nvarchar(50) NOT NULL,
        [RequestId] nvarchar(50) NOT NULL,
        [MomoOrderId] nvarchar(200) NOT NULL,
        [OrderInfo] nvarchar(255) NOT NULL,
        [ExtraData] nvarchar(1000) NOT NULL,
        [PaymentMethod] nvarchar(100) NOT NULL,
        [Amount] bigint NOT NULL,
        [OrderTotal] int NOT NULL,
        [RedeemPoints] int NOT NULL,
        [RedeemAmount] int NOT NULL,
        [State] int NOT NULL,
        [TransId] bigint NULL,
        [ResultCode] int NULL,
        [CreatedAt] datetime2(7) NOT NULL,
        [CompletedAt] datetime2(7) NULL,
        [PayUrl] nvarchar(2048) NULL,
        CONSTRAINT [PK_tblMomoPayment] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_tblMomoPayment_tblOrder_IdOrder] FOREIGN KEY ([IdOrder])
            REFERENCES [dbo].[tblOrder] ([IdOrder]) ON DELETE NO ACTION
    );
    CREATE UNIQUE INDEX [IX_tblMomoPayment_IdOrder]
        ON [dbo].[tblMomoPayment] ([IdOrder]) WHERE [State] = 0;
    CREATE UNIQUE INDEX [IX_tblMomoPayment_MomoOrderId]
        ON [dbo].[tblMomoPayment] ([MomoOrderId]);
    CREATE UNIQUE INDEX [IX_tblMomoPayment_PartnerCode_TransId]
        ON [dbo].[tblMomoPayment] ([PartnerCode], [TransId]) WHERE [TransId] IS NOT NULL;
    CREATE UNIQUE INDEX [IX_tblMomoPayment_RequestId]
        ON [dbo].[tblMomoPayment] ([RequestId]);

    CREATE TABLE [dbo].[tblPromotion] (
    [IdPromotion] int NOT NULL IDENTITY,
    [Code] nvarchar(50) COLLATE Latin1_General_100_CI_AS NOT NULL,
    [Name] nvarchar(200) NOT NULL,
    [Description] nvarchar(1000) NULL,
    [DiscountType] tinyint NOT NULL,
    [PercentValue] decimal(5,2) NULL,
    [FixedAmount] int NULL,
    [MinOrderAmount] int NOT NULL DEFAULT 0,
    [MaxDiscountAmount] int NULL,
    [ApplyToAllBranches] bit NOT NULL,
    [StartAtUtc] datetime2 NOT NULL,
    [EndAtUtc] datetime2 NOT NULL,
    [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
    [CreatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
    [UpdatedAtUtc] datetime2 NULL,
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_tblPromotion] PRIMARY KEY ([IdPromotion]),
    CONSTRAINT [CK_tblPromotion_Code] CHECK (LEN(LTRIM(RTRIM([Code]))) > 0),
    CONSTRAINT [CK_tblPromotion_Discount] CHECK (([DiscountType] = 1 AND [PercentValue] IS NOT NULL AND [PercentValue] > 0 AND [PercentValue] <= 100 AND [FixedAmount] IS NULL) OR ([DiscountType] = 2 AND [FixedAmount] IS NOT NULL AND [FixedAmount] > 0 AND [PercentValue] IS NULL AND [MaxDiscountAmount] IS NULL)),
    CONSTRAINT [CK_tblPromotion_MaxDiscountAmount] CHECK ([MaxDiscountAmount] IS NULL OR [MaxDiscountAmount] > 0),
    CONSTRAINT [CK_tblPromotion_MinOrderAmount] CHECK ([MinOrderAmount] >= 0),
    CONSTRAINT [CK_tblPromotion_Name] CHECK (LEN(LTRIM(RTRIM([Name]))) > 0),
    CONSTRAINT [CK_tblPromotion_Period] CHECK ([StartAtUtc] < [EndAtUtc])
);

CREATE TABLE [dbo].[tblOrderPromotion] (
    [IdOrder] int NOT NULL,
    [IdPromotion] int NOT NULL,
    [IdBranchSnapshot] int NOT NULL,
    [PromotionCodeSnapshot] nvarchar(50) NOT NULL,
    [PromotionNameSnapshot] nvarchar(200) NOT NULL,
    [DiscountTypeSnapshot] tinyint NOT NULL,
    [PercentValueSnapshot] decimal(5,2) NULL,
    [FixedAmountSnapshot] int NULL,
    [MinOrderAmountSnapshot] int NOT NULL,
    [MaxDiscountAmountSnapshot] int NULL,
    [EligibleAmount] int NOT NULL,
    [DiscountAmount] int NOT NULL,
    [AppliedAtUtc] datetime2 NOT NULL,
    [QuoteExpiresAtUtc] datetime2 NOT NULL,
    [ConfirmedAtUtc] datetime2 NULL,
    [RowVersion] rowversion NOT NULL,
    CONSTRAINT [PK_tblOrderPromotion] PRIMARY KEY ([IdOrder]),
    CONSTRAINT [CK_tblOrderPromotion_Code] CHECK (LEN(LTRIM(RTRIM([PromotionCodeSnapshot]))) > 0),
    CONSTRAINT [CK_tblOrderPromotion_ConfirmedAt] CHECK ([ConfirmedAtUtc] IS NULL OR [ConfirmedAtUtc] >= [AppliedAtUtc]),
    CONSTRAINT [CK_tblOrderPromotion_Discount] CHECK (([DiscountTypeSnapshot] = 1 AND [PercentValueSnapshot] IS NOT NULL AND [PercentValueSnapshot] > 0 AND [PercentValueSnapshot] <= 100 AND [FixedAmountSnapshot] IS NULL) OR ([DiscountTypeSnapshot] = 2 AND [FixedAmountSnapshot] IS NOT NULL AND [FixedAmountSnapshot] > 0 AND [PercentValueSnapshot] IS NULL AND [MaxDiscountAmountSnapshot] IS NULL)),
    CONSTRAINT [CK_tblOrderPromotion_DiscountAmount] CHECK ([DiscountAmount] > 0 AND [DiscountAmount] <= [EligibleAmount]),
    CONSTRAINT [CK_tblOrderPromotion_EligibleAmount] CHECK ([EligibleAmount] > 0 AND [MinOrderAmountSnapshot] >= 0 AND [EligibleAmount] >= [MinOrderAmountSnapshot]),
    CONSTRAINT [CK_tblOrderPromotion_MaxDiscountAmount] CHECK ([MaxDiscountAmountSnapshot] IS NULL OR ([MaxDiscountAmountSnapshot] > 0 AND [DiscountAmount] <= [MaxDiscountAmountSnapshot])),
    CONSTRAINT [CK_tblOrderPromotion_Name] CHECK (LEN(LTRIM(RTRIM([PromotionNameSnapshot]))) > 0),
    CONSTRAINT [CK_tblOrderPromotion_QuotePeriod] CHECK ([QuoteExpiresAtUtc] > [AppliedAtUtc]),
    CONSTRAINT [FK_tblOrderPromotion_tblBranch_IdBranchSnapshot] FOREIGN KEY ([IdBranchSnapshot]) REFERENCES [dbo].[tblBranch] ([IdBranch]) ON DELETE NO ACTION,
    CONSTRAINT [FK_tblOrderPromotion_tblOrder_IdOrder] FOREIGN KEY ([IdOrder]) REFERENCES [dbo].[tblOrder] ([IdOrder]) ON DELETE NO ACTION,
    CONSTRAINT [FK_tblOrderPromotion_tblPromotion_IdPromotion] FOREIGN KEY ([IdPromotion]) REFERENCES [dbo].[tblPromotion] ([IdPromotion]) ON DELETE NO ACTION
);

CREATE TABLE [dbo].[tblPromotionBranch] (
    [IdPromotion] int NOT NULL,
    [IdBranch] int NOT NULL,
    CONSTRAINT [PK_tblPromotionBranch] PRIMARY KEY ([IdPromotion], [IdBranch]),
    CONSTRAINT [FK_tblPromotionBranch_tblBranch_IdBranch] FOREIGN KEY ([IdBranch]) REFERENCES [dbo].[tblBranch] ([IdBranch]) ON DELETE NO ACTION,
    CONSTRAINT [FK_tblPromotionBranch_tblPromotion_IdPromotion] FOREIGN KEY ([IdPromotion]) REFERENCES [dbo].[tblPromotion] ([IdPromotion]) ON DELETE NO ACTION
);

CREATE INDEX [IX_tblOrderPromotion_IdBranchSnapshot] ON [dbo].[tblOrderPromotion] ([IdBranchSnapshot]);

CREATE INDEX [IX_tblOrderPromotion_IdPromotion] ON [dbo].[tblOrderPromotion] ([IdPromotion]);

CREATE UNIQUE INDEX [IX_tblPromotion_Code] ON [dbo].[tblPromotion] ([Code]);

CREATE INDEX [IX_tblPromotionBranch_IdBranch_IdPromotion] ON [dbo].[tblPromotionBranch] ([IdBranch], [IdPromotion]);
    ';

    -- Verify before COMMIT so a failed condition rolls back all additions.
    IF (SELECT COUNT(*) FROM sys.tables
        WHERE schema_id = SCHEMA_ID(N'dbo') AND name IN
            (N'tblMomoPayment', N'tblPromotion', N'tblPromotionBranch', N'tblOrderPromotion')) <> 4
        THROW 51012, N'Post-check failed: expected four new tables.', 1;

    IF EXISTS (
        SELECT 1
        FROM (VALUES
            (N'tblBooking', N'ServiceStartedAtUtc', N'datetime2', 8),
            (N'tblBooking', N'ServiceEndedAtUtc', N'datetime2', 8),
            (N'tblBooking', N'FinishedByUserId', N'int', 4),
            (N'tblOrder', N'IsPristineDraft', N'bit', 1),
            (N'tblOrder', N'VoidedAtUtc', N'datetime2', 8),
            (N'tblOrder', N'VoidedByUserId', N'int', 4),
            (N'tblOrder', N'VoidReason', N'nvarchar', 1000)
        ) AS expected(TableName, ColumnName, TypeName, ByteLength)
        WHERE NOT EXISTS (
            SELECT 1 FROM sys.columns AS c
            JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
            WHERE c.object_id = OBJECT_ID(N'dbo.' + expected.TableName, N'U')
              AND c.name = expected.ColumnName AND ty.name = expected.TypeName
              AND c.max_length = expected.ByteLength AND c.is_nullable = 1
              AND c.default_object_id = 0 AND c.is_computed = 0
              AND (ty.name <> N'datetime2' OR c.scale = 7)
        )
    )
        THROW 51013, N'Post-check failed: new column type/nullability/default mismatch.', 1;

    IF EXISTS (
        SELECT 1
        FROM (VALUES
            (N'tblBooking', N'FK_tblBooking_tblUser_FinishedByUserId', N'FinishedByUserId', N'tblUser', N'IdUser'),
            (N'tblMomoPayment', N'FK_tblMomoPayment_tblOrder_IdOrder', N'IdOrder', N'tblOrder', N'IdOrder'),
            (N'tblOrderPromotion', N'FK_tblOrderPromotion_tblOrder_IdOrder', N'IdOrder', N'tblOrder', N'IdOrder'),
            (N'tblOrderPromotion', N'FK_tblOrderPromotion_tblBranch_IdBranchSnapshot', N'IdBranchSnapshot', N'tblBranch', N'IdBranch'),
            (N'tblOrderPromotion', N'FK_tblOrderPromotion_tblPromotion_IdPromotion', N'IdPromotion', N'tblPromotion', N'IdPromotion'),
            (N'tblPromotionBranch', N'FK_tblPromotionBranch_tblPromotion_IdPromotion', N'IdPromotion', N'tblPromotion', N'IdPromotion'),
            (N'tblPromotionBranch', N'FK_tblPromotionBranch_tblBranch_IdBranch', N'IdBranch', N'tblBranch', N'IdBranch')
        ) AS expected(ChildTable, FKName, ChildColumn, ParentTable, ParentColumn)
        WHERE NOT EXISTS (
            SELECT 1 FROM sys.foreign_keys AS fk
            JOIN sys.foreign_key_columns AS fkc ON fkc.constraint_object_id = fk.object_id
            JOIN sys.columns AS child ON child.object_id = fkc.parent_object_id AND child.column_id = fkc.parent_column_id
            JOIN sys.columns AS parent ON parent.object_id = fkc.referenced_object_id AND parent.column_id = fkc.referenced_column_id
            WHERE fk.parent_object_id = OBJECT_ID(N'dbo.' + expected.ChildTable, N'U')
              AND fk.referenced_object_id = OBJECT_ID(N'dbo.' + expected.ParentTable, N'U')
              AND fk.name = expected.FKName AND child.name = expected.ChildColumn AND parent.name = expected.ParentColumn
              AND fk.is_disabled = 0 AND fk.is_not_trusted = 0
              AND fk.delete_referential_action = 0 AND fk.update_referential_action = 0
              AND (SELECT COUNT(*) FROM sys.foreign_key_columns WHERE constraint_object_id = fk.object_id) = 1
        )
    )
        THROW 51014, N'Post-check failed: expected seven enabled, trusted NO ACTION foreign keys with exact columns.', 1;

    IF EXISTS (
        SELECT 1
        FROM (VALUES
            (N'tblBooking', N'IX_tblBooking_FinishedByUserId', 0, N'FinishedByUserId', CONVERT(nvarchar(128), NULL), CONVERT(nvarchar(200), NULL)),
            (N'tblMomoPayment', N'IX_tblMomoPayment_IdOrder', 1, N'IdOrder', NULL, N'[State]=0'),
            (N'tblMomoPayment', N'IX_tblMomoPayment_MomoOrderId', 1, N'MomoOrderId', NULL, NULL),
            (N'tblMomoPayment', N'IX_tblMomoPayment_PartnerCode_TransId', 1, N'PartnerCode', N'TransId', N'[TransId]ISNOTNULL'),
            (N'tblMomoPayment', N'IX_tblMomoPayment_RequestId', 1, N'RequestId', NULL, NULL),
            (N'tblOrderPromotion', N'IX_tblOrderPromotion_IdBranchSnapshot', 0, N'IdBranchSnapshot', NULL, NULL),
            (N'tblOrderPromotion', N'IX_tblOrderPromotion_IdPromotion', 0, N'IdPromotion', NULL, NULL),
            (N'tblPromotion', N'IX_tblPromotion_Code', 1, N'Code', NULL, NULL),
            (N'tblPromotionBranch', N'IX_tblPromotionBranch_IdBranch_IdPromotion', 0, N'IdBranch', N'IdPromotion', NULL)
        ) AS expected(TableName, IndexName, IsUnique, FirstColumn, SecondColumn, FilterText)
        WHERE NOT EXISTS (
            SELECT 1 FROM sys.indexes AS i
            WHERE i.object_id = OBJECT_ID(N'dbo.' + expected.TableName, N'U')
              AND i.name = expected.IndexName AND i.is_unique = expected.IsUnique
              AND i.is_disabled = 0 AND i.is_primary_key = 0 AND i.type = 2
              AND ISNULL(REPLACE(REPLACE(REPLACE(i.filter_definition, N' ', N''), N'(', N''), N')', N''), N'') = ISNULL(expected.FilterText, N'')
              AND (SELECT COUNT(*) FROM sys.index_columns WHERE object_id = i.object_id AND index_id = i.index_id AND key_ordinal > 0) = CASE WHEN expected.SecondColumn IS NULL THEN 1 ELSE 2 END
              AND EXISTS (SELECT 1 FROM sys.index_columns AS ic JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                          WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal = 1 AND c.name = expected.FirstColumn)
              AND (expected.SecondColumn IS NULL OR EXISTS (
                  SELECT 1 FROM sys.index_columns AS ic JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                  WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal = 2 AND c.name = expected.SecondColumn))
        )
    )
        THROW 51015, N'Post-check failed: index key/uniqueness/filter mismatch.', 1;

    IF (SELECT COUNT(*) FROM sys.check_constraints
        WHERE parent_object_id IN (OBJECT_ID(N'dbo.tblPromotion'), OBJECT_ID(N'dbo.tblOrderPromotion'))
          AND is_disabled = 0 AND is_not_trusted = 0) <> 14
        THROW 51016, N'Post-check failed: expected fourteen enabled, trusted promotion CHECK constraints.', 1;

    COMMIT TRANSACTION;
    SELECT N'COMMITTED' AS Result, DB_NAME() AS DatabaseName,
        SERVERPROPERTY('ServerName') AS ServerName,
        7 AS AddedColumns, 4 AS CreatedTables, 7 AS AddedForeignKeys,
        9 AS AddedIndexesExcludingPrimaryKeys, 14 AS AddedCheckConstraints,
        N'Migration history was not modified.' AS HistoryStatus;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0
        ROLLBACK TRANSACTION;
    THROW;
END CATCH;
