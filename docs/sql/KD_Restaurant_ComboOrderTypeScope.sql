-- Additive Combo serving scope only. Checkpoint 3944d41. No migration/history writes.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 10000;
IF DB_NAME()<>N'KD_Restaurant' OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS'
 OR DATABASEPROPERTYEX(DB_NAME(),'Status')<>N'ONLINE' OR @@TRANCOUNT<>0 THROW 51000,'Wrong target or open transaction',1;
DECLARE @backup nvarchar(4000)=N'C:\Program Files\Microsoft SQL Server\MSSQL16.SQLEXPRESS\MSSQL\Backup\KD_Restaurant_Pre_ComboOrderTypeScope_20261204_232043137_f2c41670aba14bb4a98dbacde18ca2bb.bak';
RESTORE VERIFYONLY FROM DISK=@backup WITH CHECKSUM;
BEGIN TRY
 BEGIN TRANSACTION;
 IF OBJECT_ID(N'dbo.tblCombo',N'U') IS NULL OR COL_LENGTH('dbo.tblCombo','OrderTypeScope') IS NOT NULL
  THROW 51001,'Unexpected Combo schema; stop without overwrite',1;
 IF NOT EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID('dbo.tblCombo') AND c.name='IdCombo' AND c.system_type_id=56 AND c.is_nullable=0)
  THROW 51002,'Combo PK column differs',1;
 IF EXISTS(SELECT 1 FROM sys.objects WHERE name IN('DF_tblCombo_OrderTypeScope','CK_tblCombo_OrderTypeScope'))
  THROW 51003,'Constraint name already exists',1;
 DECLARE @cols nvarchar(max),@sql nvarchar(max),@before varbinary(32),@after varbinary(32),@rows bigint;
 SELECT @cols=STRING_AGG(CONVERT(nvarchar(max),QUOTENAME(name)),N',') WITHIN GROUP(ORDER BY column_id)
  FROM sys.columns WHERE object_id=OBJECT_ID('dbo.tblCombo');
 SELECT @rows=COUNT_BIG(*) FROM dbo.tblCombo WITH(TABLOCK,HOLDLOCK);
 SET @sql=N'DECLARE @j nvarchar(max)=(SELECT '+@cols+N' FROM dbo.tblCombo ORDER BY IdCombo FOR JSON PATH,INCLUDE_NULL_VALUES);SET @h=HASHBYTES(''SHA2_256'',CONVERT(varbinary(max),@j));';
 EXEC sys.sp_executesql @sql,N'@h varbinary(32) OUTPUT',@h=@before OUTPUT;
 ALTER TABLE dbo.tblCombo ADD OrderTypeScope tinyint NOT NULL CONSTRAINT DF_tblCombo_OrderTypeScope DEFAULT(3) WITH VALUES;
 EXEC(N'ALTER TABLE dbo.tblCombo WITH CHECK ADD CONSTRAINT CK_tblCombo_OrderTypeScope CHECK(OrderTypeScope IN(1,2,3));
 IF EXISTS(SELECT 1 FROM dbo.tblCombo WHERE OrderTypeScope<>3) THROW 51004,''Historical default differs'',1;');
 EXEC sys.sp_executesql @sql,N'@h varbinary(32) OUTPUT',@h=@after OUTPUT;
 IF @before<>@after OR @rows<>(SELECT COUNT_BIG(*) FROM dbo.tblCombo) THROW 51005,'Historical Combo changed; rollback',1;
 IF NOT EXISTS(SELECT 1 FROM sys.columns c JOIN sys.default_constraints d ON d.object_id=c.default_object_id
  WHERE c.object_id=OBJECT_ID('dbo.tblCombo') AND c.name='OrderTypeScope' AND c.system_type_id=48 AND c.is_nullable=0 AND d.name='DF_tblCombo_OrderTypeScope')
  OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.tblCombo') AND name='CK_tblCombo_OrderTypeScope' AND is_disabled=0 AND is_not_trusted=0)
  THROW 51006,'Post-create metadata validation failed',1;
 COMMIT TRANSACTION;
 SELECT 'COMMITTED' Result,@rows HistoricalCombos,CONVERT(varchar(64),@before,2) PreservedOldColumnsSHA256;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
