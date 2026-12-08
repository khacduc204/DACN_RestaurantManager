-- REVIEW ONLY. Requires separate approval before execution on the production database.
-- Case C: restore the audit storage required by the existing application, without replaying migrations.
-- No backfill, no migration-history write, no modification of existing business tables.
SET NOCOUNT ON;
SET XACT_ABORT ON;

-- Never join, commit or roll back a transaction belonging to the caller.
IF @@TRANCOUNT <> 0
    THROW 51000, 'Run on a dedicated connection with no open transaction.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    IF CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')) COLLATE Latin1_General_100_BIN2
            <> N'KHACDUC204\SQLEXPRESS' COLLATE Latin1_General_100_BIN2
        OR DB_NAME() COLLATE Latin1_General_100_BIN2 <> N'KD_Restaurant' COLLATE Latin1_General_100_BIN2
        THROW 51001, 'Wrong server/database. Expected KHACDUC204\SQLEXPRESS / KD_Restaurant.', 1;
    IF CONVERT(nvarchar(60), DATABASEPROPERTYEX(DB_NAME(), 'Status')) <> N'ONLINE'
        OR CONVERT(nvarchar(60), DATABASEPROPERTYEX(DB_NAME(), 'Updateability')) <> N'READ_WRITE'
        THROW 51002, 'Database must be ONLINE and READ_WRITE.', 1;
    IF ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION'), 0) <> 1
        OR ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'CREATE TABLE'), 0) <> 1
        OR ISNULL(HAS_PERMS_BY_NAME(N'dbo', 'SCHEMA', 'ALTER'), 0) <> 1
        OR ISNULL(HAS_PERMS_BY_NAME(N'dbo.tblBooking', 'OBJECT', 'REFERENCES'), 0) <> 1
        OR ISNULL(HAS_PERMS_BY_NAME(N'dbo.tblUser', 'OBJECT', 'REFERENCES'), 0) <> 1
        THROW 51003, 'Insufficient metadata/DDL/reference permissions; stop for review.', 1;

    IF EXISTS (SELECT 1 FROM sys.objects WHERE name = N'BookingCancellation')
        THROW 51004, 'An object named BookingCancellation already exists. Do not reuse or overwrite it.', 1;
    IF OBJECT_ID(N'dbo.tblBooking', N'U') IS NULL OR OBJECT_ID(N'dbo.tblUser', N'U') IS NULL
        THROW 51005, 'Required dbo.tblBooking / dbo.tblUser tables are missing.', 1;

    -- FK principal types and single-column primary keys must be proven, not inferred from names.
    IF (SELECT COUNT(*) FROM sys.columns
        WHERE (object_id = OBJECT_ID(N'dbo.tblBooking') AND name = N'IdBooking'
            OR object_id = OBJECT_ID(N'dbo.tblUser') AND name = N'IdUser')
          AND system_type_id = 56 AND user_type_id = 56 AND max_length = 4
          AND is_nullable = 0 AND is_computed = 0) <> 2
        THROW 51006, 'Principal keys must be non-null, non-computed built-in int columns.', 1;
    IF EXISTS (
        SELECT 1 FROM (VALUES (OBJECT_ID(N'dbo.tblBooking'), N'IdBooking'),
                             (OBJECT_ID(N'dbo.tblUser'), N'IdUser')) AS expected(ObjectId, ColumnName)
        WHERE NOT EXISTS (
            SELECT 1 FROM sys.key_constraints pk
            JOIN sys.index_columns ic ON ic.object_id = pk.parent_object_id AND ic.index_id = pk.unique_index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            JOIN sys.indexes ix ON ix.object_id = pk.parent_object_id AND ix.index_id = pk.unique_index_id
            WHERE pk.parent_object_id = expected.ObjectId AND pk.type = 'PK'
                AND c.name = expected.ColumnName AND ic.key_ordinal = 1 AND ix.is_disabled = 0
                AND (SELECT COUNT(*) FROM sys.index_columns keysOnly
                    WHERE keysOnly.object_id = pk.parent_object_id AND keysOnly.index_id = pk.unique_index_id
                        AND keysOnly.key_ordinal > 0) = 1))
        THROW 51007, 'Principal single-column primary keys are not compatible.', 1;

    IF EXISTS (SELECT 1 FROM sys.objects WHERE schema_id = SCHEMA_ID(N'dbo') AND name IN (
        N'PK_BookingCancellation', N'FK_BookingCancellation_tblBooking_BookingId',
        N'FK_BookingCancellation_tblUser_CancelledByUserId'))
        OR EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BookingCancellation_CancelledByUserId')
        THROW 51008, 'A proposed constraint/index name already exists. Review before proceeding.', 1;

    CREATE TABLE [dbo].[BookingCancellation] (
        [BookingId] int NOT NULL,
        [CancelledByUserId] int NOT NULL,
        [CancelledAtUtc] datetime2(7) NOT NULL,
        [Reason] nvarchar(255) NULL,
        CONSTRAINT [PK_BookingCancellation] PRIMARY KEY CLUSTERED ([BookingId]),
        CONSTRAINT [FK_BookingCancellation_tblBooking_BookingId] FOREIGN KEY ([BookingId])
            REFERENCES [dbo].[tblBooking] ([IdBooking]) ON DELETE NO ACTION ON UPDATE NO ACTION,
        CONSTRAINT [FK_BookingCancellation_tblUser_CancelledByUserId] FOREIGN KEY ([CancelledByUserId])
            REFERENCES [dbo].[tblUser] ([IdUser]) ON DELETE NO ACTION ON UPDATE NO ACTION
    );
    CREATE NONCLUSTERED INDEX [IX_BookingCancellation_CancelledByUserId]
        ON [dbo].[BookingCancellation] ([CancelledByUserId]);

    DECLARE @audit int = OBJECT_ID(N'dbo.BookingCancellation', N'U');
    IF @audit IS NULL OR (SELECT COUNT(*) FROM sys.columns WHERE object_id = @audit) <> 4
        THROW 51009, 'Postflight: table/column count mismatch.', 1;
    IF EXISTS (
        SELECT 1 FROM (VALUES (N'BookingId', 56, 4, 0, 0), (N'CancelledByUserId', 56, 4, 0, 0),
            (N'CancelledAtUtc', 42, 8, 0, 7), (N'Reason', 231, 510, 1, 0))
            AS expected(ColumnName, TypeId, MaxLength, IsNullable, ScaleValue)
        LEFT JOIN sys.columns c ON c.object_id = @audit AND c.name = expected.ColumnName
        WHERE c.column_id IS NULL OR c.system_type_id <> expected.TypeId OR c.user_type_id <> expected.TypeId
            OR c.max_length <> expected.MaxLength OR c.is_nullable <> expected.IsNullable
            OR c.scale <> expected.ScaleValue OR c.is_identity <> 0 OR c.is_computed <> 0 OR c.default_object_id <> 0)
        THROW 51010, 'Postflight: type/nullability/identity/default mismatch.', 1;
    IF (SELECT COUNT(*) FROM sys.key_constraints WHERE parent_object_id = @audit AND type = 'PK'
            AND name = N'PK_BookingCancellation') <> 1
        OR (SELECT COUNT(*) FROM sys.index_columns WHERE object_id = @audit AND index_id = 1 AND key_ordinal > 0) <> 1
        OR NOT EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c
            ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE ic.object_id = @audit AND ic.index_id = 1 AND ic.key_ordinal = 1 AND c.name = N'BookingId')
        THROW 51011, 'Postflight: primary key mismatch.', 1;
    IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = @audit) <> 2
        OR EXISTS (
            SELECT 1 FROM (VALUES
                (N'FK_BookingCancellation_tblBooking_BookingId', N'BookingId', OBJECT_ID(N'dbo.tblBooking'), N'IdBooking'),
                (N'FK_BookingCancellation_tblUser_CancelledByUserId', N'CancelledByUserId', OBJECT_ID(N'dbo.tblUser'), N'IdUser'))
                AS expected(FkName, ColumnName, PrincipalId, PrincipalColumn)
            WHERE NOT EXISTS (
                SELECT 1 FROM sys.foreign_keys fk JOIN sys.foreign_key_columns fc ON fc.constraint_object_id = fk.object_id
                JOIN sys.columns child ON child.object_id = fc.parent_object_id AND child.column_id = fc.parent_column_id
                JOIN sys.columns principal ON principal.object_id = fc.referenced_object_id AND principal.column_id = fc.referenced_column_id
                WHERE fk.parent_object_id = @audit AND fk.name = expected.FkName AND child.name = expected.ColumnName
                    AND fc.referenced_object_id = expected.PrincipalId AND principal.name = expected.PrincipalColumn
                    AND fk.delete_referential_action = 0 AND fk.update_referential_action = 0
                    AND fk.is_disabled = 0 AND fk.is_not_trusted = 0
                    AND (SELECT COUNT(*) FROM sys.foreign_key_columns k WHERE k.constraint_object_id = fk.object_id) = 1))
        THROW 51012, 'Postflight: FK definition/trust/delete behavior mismatch.', 1;
    IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id = @audit AND index_id > 0) <> 2
        OR NOT EXISTS (SELECT 1 FROM sys.indexes ix JOIN sys.index_columns ic
            ON ic.object_id = ix.object_id AND ic.index_id = ix.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE ix.object_id = @audit AND ix.name = N'IX_BookingCancellation_CancelledByUserId'
                AND ix.type = 2 AND ix.is_unique = 0 AND ix.has_filter = 0 AND ix.is_disabled = 0
                AND ic.key_ordinal = 1 AND ic.is_included_column = 0 AND ic.is_descending_key = 0
                AND c.name = N'CancelledByUserId'
                AND (SELECT COUNT(*) FROM sys.index_columns k
                    WHERE k.object_id = @audit AND k.index_id = ix.index_id) = 1)
        THROW 51013, 'Postflight: audit index mismatch.', 1;
    IF EXISTS (SELECT 1 FROM sys.default_constraints WHERE parent_object_id = @audit)
        OR EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = @audit)
        OR EXISTS (SELECT 1 FROM sys.triggers WHERE parent_id = @audit)
        OR EXISTS (SELECT 1 FROM dbo.BookingCancellation)
        THROW 51014, 'Postflight: unexpected defaults/checks/triggers/data.', 1;
    IF DB_NAME() COLLATE Latin1_General_100_BIN2 <> N'KD_Restaurant' COLLATE Latin1_General_100_BIN2
        OR @@TRANCOUNT <> 1 OR XACT_STATE() <> 1
        THROW 51015, 'Postflight: database/transaction state mismatch.', 1;

    COMMIT TRANSACTION;
    SELECT N'CREATED_AND_VERIFIED' AS Result, DB_NAME() AS DatabaseName,
        N'dbo.BookingCancellation' AS TableName;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
