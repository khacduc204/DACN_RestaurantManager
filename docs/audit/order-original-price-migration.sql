-- Targeted deployment of existing migration:
-- 20261117113258_AddOrderOriginalPriceSnapshot (EF Core 9.0.5).
-- Body reviewed from:
-- dotnet ef migrations script 20261114163919_AddMomoPaymentRequests
--   20261117113258_AddOrderOriginalPriceSnapshot --no-build
-- Development/test target confirmed by the owner on 2026-11-17.
-- Existing migration history is empty despite an existing legacy schema.
-- Apply ONLY this migration; do not run the full migration chain or invent a baseline.
-- Existing rows retain NULL for unknown historical original prices.
-- Re-running is safe when both the column and history entry match.
USE [KD_Restaurant];
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF DB_NAME() <> N'KD_Restaurant'
    THROW 51000, 'Unexpected target database.', 1;
-- @@SERVERNAME still contains the old machine name on this installation.
IF CONVERT(nvarchar(128), SERVERPROPERTY('MachineName')) <> N'KHACDUC204'
    OR CONVERT(nvarchar(128), SERVERPROPERTY('InstanceName')) <> N'SQLEXPRESS'
    THROW 51001, 'Unexpected SQL Server machine/instance.', 1;
IF OBJECT_ID(N'dbo.tblOrder_detail', N'U') IS NULL
    OR OBJECT_ID(N'dbo.tblOrder', N'U') IS NULL
    OR OBJECT_ID(N'dbo.__EFMigrationsHistory', N'U') IS NULL
    THROW 51002, 'Expected existing order schema and migration history table.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    DECLARE @Recorded bit = 0;
    IF EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WITH (UPDLOCK, HOLDLOCK)
               WHERE MigrationId = N'20261117113258_AddOrderOriginalPriceSnapshot')
        SET @Recorded = 1;

    DECLARE @ColumnExists bit = 0;
    IF EXISTS (SELECT 1 FROM sys.columns
               WHERE object_id = OBJECT_ID(N'dbo.tblOrder_detail') AND name = N'OriginalPrice')
        SET @ColumnExists = 1;

    IF @ColumnExists <> @Recorded
        THROW 51003, 'Column/history disagree; reconcile manually before deployment.', 1;

    IF @ColumnExists = 1
    BEGIN
        IF NOT EXISTS (SELECT 1 FROM sys.columns
                       WHERE object_id = OBJECT_ID(N'dbo.tblOrder_detail')
                         AND name = N'OriginalPrice' AND system_type_id = TYPE_ID(N'int')
                         AND is_nullable = 1 AND default_object_id = 0 AND is_computed = 0)
            THROW 51004, 'Existing OriginalPrice does not match nullable int snapshot mapping.', 1;
        PRINT 'Snapshot migration already applied; no changes.';
    END
    ELSE
    BEGIN
        IF (SELECT COUNT(*) FROM sys.columns
            WHERE object_id = OBJECT_ID(N'dbo.tblOrder_detail')
              AND name IN (N'Id', N'IdOrder', N'IdMenuItem', N'IdCombo', N'Quantity', N'PriceSale', N'Amount')
              AND system_type_id = TYPE_ID(N'int')) <> 7
            THROW 51005, 'Unexpected existing order-detail columns; inspect schema first.', 1;

        -- The Up SQL of the existing migration, restricted to the verified dbo schema.
        ALTER TABLE [dbo].[tblOrder_detail] ADD [OriginalPrice] int NULL;
        INSERT INTO [dbo].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261117113258_AddOrderOriginalPriceSnapshot', N'9.0.5');
        PRINT 'Applied only AddOrderOriginalPriceSnapshot; legacy migrations remain unbaselined.';
    END;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

SELECT MigrationId, ProductVersion FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;
SELECT name, TYPE_NAME(system_type_id) AS SqlType, is_nullable, default_object_id
FROM sys.columns
WHERE object_id = OBJECT_ID(N'dbo.tblOrder_detail') AND name = N'OriginalPrice';
