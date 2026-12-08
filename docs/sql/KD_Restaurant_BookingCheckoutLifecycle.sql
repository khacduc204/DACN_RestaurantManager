SET NOCOUNT ON;
SET XACT_ABORT ON;
IF CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS' OR DB_NAME()<>N'KD_Restaurant' THROW 51000,'Wrong deployment target',1;
IF CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))<>N'ONLINE' OR @@TRANCOUNT<>0 THROW 51001,'Database not online or connection has open transaction',1;
IF OBJECT_ID(N'dbo.tblBooking',N'U') IS NULL THROW 51002,'Booking prerequisite missing',1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF COL_LENGTH(N'dbo.tblBooking',N'CheckoutCompleted') IS NULL
  ALTER TABLE dbo.tblBooking ADD CheckoutCompleted bit NOT NULL CONSTRAINT DF_tblBooking_CheckoutCompleted DEFAULT(1) WITH VALUES;
 IF COL_LENGTH(N'dbo.tblBooking',N'CheckoutRequestKey') IS NULL
  ALTER TABLE dbo.tblBooking ADD CheckoutRequestKey uniqueidentifier NULL;
 IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblBooking') AND name=N'CheckoutCompleted' AND system_type_id=104 AND is_nullable=0)
 OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblBooking') AND name=N'CheckoutRequestKey' AND system_type_id=36 AND is_nullable=1)
  THROW 51003,'Checkout column schema mismatch',1;
 IF NOT EXISTS(SELECT 1 FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id WHERE c.object_id=OBJECT_ID(N'dbo.tblBooking') AND c.name=N'CheckoutCompleted' AND REPLACE(REPLACE(d.definition,'(',''),')','')='1')
  THROW 51004,'Checkout default must be 1',1;
 IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.tblBooking') AND name=N'UX_tblBooking_CheckoutRequestKey')
  EXEC(N'CREATE UNIQUE INDEX UX_tblBooking_CheckoutRequestKey ON dbo.tblBooking(CheckoutRequestKey) WHERE CheckoutRequestKey IS NOT NULL');
 IF NOT EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE i.object_id=OBJECT_ID(N'dbo.tblBooking') AND i.name=N'UX_tblBooking_CheckoutRequestKey' AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=1 AND REPLACE(REPLACE(REPLACE(REPLACE(i.filter_definition,'[',''),']',''),'(',''),')','')='CheckoutRequestKey IS NOT NULL' AND ic.key_ordinal=1 AND c.name=N'CheckoutRequestKey')
 OR (SELECT COUNT(*) FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id=ic.object_id AND i.index_id=ic.index_id WHERE i.object_id=OBJECT_ID(N'dbo.tblBooking') AND i.name=N'UX_tblBooking_CheckoutRequestKey')<>1
  THROW 51005,'Checkout unique filtered index mismatch',1;
 COMMIT TRANSACTION;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
