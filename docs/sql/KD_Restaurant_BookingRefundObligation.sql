-- Run after verified backup in a standalone session. Existing tables are never altered.
SET XACT_ABORT ON;
IF DB_NAME() <> N'KD_Restaurant' OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) <> N'KHACDUC204\SQLEXPRESS'
    THROW 51000, 'Wrong target', 1;
IF @@TRANCOUNT <> 0 THROW 51001, 'Use a standalone session', 1;
BEGIN TRY
BEGIN TRANSACTION;
DECLARE @created bit=0;
IF OBJECT_ID(N'dbo.tblBookingRefundObligation') IS NULL
BEGIN
CREATE TABLE dbo.tblBookingRefundObligation (
    BookingId int NOT NULL PRIMARY KEY REFERENCES dbo.BookingCancellation(BookingId),
    NoShow bit NOT NULL,
    Basis bigint NOT NULL, Fee bigint NOT NULL, PointValue bigint NOT NULL,
    UsedPoints bigint NOT NULL, ReversedEarn bigint NOT NULL,
    Captured bigint NOT NULL, Deducted bigint NOT NULL, Due bigint NOT NULL,
    SourcesJson nvarchar(max) NOT NULL, HistoryJson nvarchar(max) NOT NULL,
    Version rowversion NOT NULL,
    CONSTRAINT CK_BookingRefund_Snapshot CHECK (
        Basis >= 0 AND Fee BETWEEN 0 AND Basis AND PointValue BETWEEN 0 AND Basis
        AND UsedPoints >= 0 AND ReversedEarn >= 0 AND Captured BETWEEN 0 AND Basis
        AND Deducted BETWEEN 0 AND Captured AND Due BETWEEN 0 AND Captured-Deducted
        AND (NoShow=1 OR (Fee=0 AND Deducted=0))),
    CONSTRAINT CK_BookingRefund_Json CHECK (ISJSON(SourcesJson)=1 AND ISJSON(HistoryJson)=1)
);
SET @created=1;
END;
DECLARE @id int=OBJECT_ID(N'dbo.tblBookingRefundObligation',N'U');
IF @id IS NULL OR (SELECT COUNT(*) FROM sys.columns WHERE object_id=@id)<>13
 OR EXISTS (
    SELECT name,system_type_id,max_length,is_nullable,is_identity,is_computed FROM sys.columns WHERE object_id=@id
    EXCEPT
    SELECT n,t,l,0,0,0 FROM (VALUES
        ('BookingId',56,4),('NoShow',104,1),('Basis',127,8),('Fee',127,8),('PointValue',127,8),
        ('UsedPoints',127,8),('ReversedEarn',127,8),('Captured',127,8),('Deducted',127,8),
        ('Due',127,8),('SourcesJson',231,-1),('HistoryJson',231,-1),('Version',189,8)
    ) v(n,t,l))
 THROW 51002, 'Unexpected table or columns', 1;
IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id=@id)<>1
 OR NOT EXISTS (SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
    WHERE i.object_id=@id AND i.is_primary_key=1 AND i.is_unique=1 AND i.is_disabled=0 AND i.type=1
      AND k.key_ordinal=1 AND COL_NAME(@id,k.column_id)='BookingId')
 OR (SELECT COUNT(*) FROM sys.index_columns WHERE object_id=@id)<>1
 THROW 51003, 'Unexpected primary key or index', 1;
IF (SELECT COUNT(*) FROM sys.foreign_key_columns WHERE parent_object_id=@id)<>1
 OR NOT EXISTS (SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
    WHERE f.parent_object_id=@id AND f.referenced_object_id=OBJECT_ID(N'dbo.BookingCancellation')
      AND COL_NAME(@id,k.parent_column_id)='BookingId' AND COL_NAME(f.referenced_object_id,k.referenced_column_id)='BookingId'
      AND f.is_disabled=0 AND f.is_not_trusted=0 AND f.delete_referential_action=0 AND f.update_referential_action=0)
 THROW 51004, 'Unexpected foreign key', 1;
IF (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id=@id)<>2
 OR (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id=@id AND is_disabled=0 AND is_not_trusted=0
     AND name IN ('CK_BookingRefund_Snapshot','CK_BookingRefund_Json'))<>2
 THROW 51005, 'Unexpected check constraints', 1;
COMMIT;
SELECT @created AS CreatedThisRun;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK;
    THROW;
END CATCH;
