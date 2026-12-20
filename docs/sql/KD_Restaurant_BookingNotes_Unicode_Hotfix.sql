-- Approved GĐ2.1 hotfix. Run only after COPY_ONLY/CHECKSUM backup and
-- RESTORE VERIFYONLY WITH CHECKSUM. No repair/backfill of historical text.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 10000;
IF CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS'
 OR DB_NAME()<>N'KD_Restaurant' THROW 51000,'Wrong hotfix target.',1;
IF @@TRANCOUNT<>0 THROW 51001,'Existing transaction; stop.',1;
BEGIN TRY
 BEGIN TRANSACTION;
 DECLARE @Columns TABLE(ObjectId int,ColumnId int,TypeId int,ByteLength int,Nullable bit);
 INSERT @Columns SELECT object_id,column_id,system_type_id,max_length,is_nullable
 FROM sys.columns WHERE (object_id=OBJECT_ID(N'dbo.tblBooking',N'U') AND name=N'Note')
 OR (object_id=OBJECT_ID(N'dbo.tblOrder',N'U') AND name=N'Notes');
 IF (SELECT COUNT(*) FROM @Columns)<>2 OR EXISTS(SELECT 1 FROM @Columns
   WHERE Nullable<>1 OR NOT((TypeId=167 AND ByteLength=255) OR(TypeId=231 AND ByteLength=510)))
   THROW 51002,'Unexpected note schema; stop.',1;
 IF EXISTS(SELECT 1 FROM @Columns c JOIN sys.index_columns i ON i.object_id=c.ObjectId AND i.column_id=c.ColumnId)
 OR EXISTS(SELECT 1 FROM @Columns c JOIN sys.foreign_key_columns f
   ON (f.parent_object_id=c.ObjectId AND f.parent_column_id=c.ColumnId)
   OR (f.referenced_object_id=c.ObjectId AND f.referenced_column_id=c.ColumnId))
 OR EXISTS(SELECT 1 FROM @Columns c JOIN sys.sql_expression_dependencies d
   ON d.referenced_id=c.ObjectId AND d.referenced_minor_id=c.ColumnId WHERE d.is_schema_bound_reference=1)
   THROW 51003,'Indexed/FK/schema-bound note dependency; review first.',1;
 IF EXISTS(SELECT 1 FROM @Columns WHERE ObjectId=OBJECT_ID(N'dbo.tblBooking') AND TypeId=167)
   ALTER TABLE dbo.tblBooking ALTER COLUMN Note nvarchar(255) NULL;
 IF EXISTS(SELECT 1 FROM @Columns WHERE ObjectId=OBJECT_ID(N'dbo.tblOrder') AND TypeId=167)
   ALTER TABLE dbo.tblOrder ALTER COLUMN Notes nvarchar(255) NULL;
 IF (SELECT COUNT(*) FROM sys.columns WHERE system_type_id=231 AND max_length=510 AND is_nullable=1
   AND ((object_id=OBJECT_ID(N'dbo.tblBooking') AND name=N'Note')
   OR(object_id=OBJECT_ID(N'dbo.tblOrder') AND name=N'Notes')))<>2
   THROW 51004,'Unicode post-check failed.',1;
 COMMIT TRANSACTION;
 SELECT N'VERIFIED: both note columns are nvarchar(255) NULL; historical content not repaired.' Result;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
