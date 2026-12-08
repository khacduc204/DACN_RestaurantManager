SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 15000;
IF @@TRANCOUNT<>0 OR DB_NAME()<>N'KD_Restaurant' OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS' OR DATABASEPROPERTYEX(DB_NAME(),'Status')<>N'ONLINE'
 THROW 51000,'Wrong target/state',1;
-- This backup was created and VERIFYONLY WITH CHECKSUM completed immediately before deployment.
DECLARE @backup nvarchar(4000)=N'C:\Program Files\Microsoft SQL Server\MSSQL16.SQLEXPRESS\MSSQL\Backup\KD_Restaurant_Pre_Combo_20261203_183422350_7360C09BBE3A4CA894486C8DDB2D98B9.bak';
RESTORE VERIFYONLY FROM DISK=@backup WITH CHECKSUM;
BEGIN TRY
 BEGIN TRANSACTION;
 IF OBJECT_ID('dbo.tblCombo') IS NOT NULL OR OBJECT_ID('dbo.tblComboItem') IS NOT NULL OR OBJECT_ID('dbo.tblComboBranch') IS NOT NULL OR OBJECT_ID('dbo.tblOrderComboComponent') IS NOT NULL
  OR COL_LENGTH('dbo.tblOrder_detail','ComboNameSnapshot') IS NOT NULL OR COL_LENGTH('dbo.tblPromotion','ProductScope') IS NOT NULL OR COL_LENGTH('dbo.tblOrderPromotion','ProductScopeSnapshot') IS NOT NULL
  THROW 51001,'Unexpected existing schema; no overwrite',1;
 IF EXISTS(SELECT 1 FROM dbo.tblOrder_detail WHERE IdCombo IS NOT NULL)
  THROW 51002,'Legacy Combo references require review',1;
 DECLARE @orders bigint=(SELECT COUNT_BIG(*) FROM dbo.tblOrder_detail),@promos bigint=(SELECT COUNT_BIG(*) FROM dbo.tblPromotion);
 CREATE TABLE dbo.tblCombo(
  IdCombo int IDENTITY NOT NULL CONSTRAINT PK_tblCombo PRIMARY KEY,Name nvarchar(200) NOT NULL,
  Description nvarchar(1000) NULL,Image nvarchar(500) NULL,Price int NOT NULL,
  IsActive bit NOT NULL CONSTRAINT DF_tblCombo_IsActive DEFAULT(1),ApplyToAllBranches bit NOT NULL CONSTRAINT DF_tblCombo_All DEFAULT(1),
  CreatedAtUtc datetime2(7) NOT NULL CONSTRAINT DF_tblCombo_Created DEFAULT(SYSUTCDATETIME()),UpdatedAtUtc datetime2(7) NULL,RowVersion rowversion NOT NULL,
  CONSTRAINT CK_tblCombo_Price CHECK(Price>0),CONSTRAINT CK_tblCombo_Name CHECK(LEN(LTRIM(RTRIM(Name)))>0));
 CREATE TABLE dbo.tblComboItem(IdCombo int NOT NULL,IdMenuItem int NOT NULL,Quantity int NOT NULL,
  CONSTRAINT PK_tblComboItem PRIMARY KEY(IdCombo,IdMenuItem),CONSTRAINT CK_tblComboItem_Quantity CHECK(Quantity>0),
  CONSTRAINT FK_tblComboItem_Combo FOREIGN KEY(IdCombo) REFERENCES dbo.tblCombo(IdCombo),
  CONSTRAINT FK_tblComboItem_Menu FOREIGN KEY(IdMenuItem) REFERENCES dbo.tblMenuItem(IdMenuItem));
 CREATE INDEX IX_tblComboItem_IdMenuItem ON dbo.tblComboItem(IdMenuItem);
 CREATE TABLE dbo.tblComboBranch(IdCombo int NOT NULL,IdBranch int NOT NULL,
  CONSTRAINT PK_tblComboBranch PRIMARY KEY(IdCombo,IdBranch),
  CONSTRAINT FK_tblComboBranch_Combo FOREIGN KEY(IdCombo) REFERENCES dbo.tblCombo(IdCombo),
  CONSTRAINT FK_tblComboBranch_Branch FOREIGN KEY(IdBranch) REFERENCES dbo.tblBranch(IdBranch));
 CREATE INDEX IX_tblComboBranch_IdBranch_IdCombo ON dbo.tblComboBranch(IdBranch,IdCombo);
 CREATE TABLE dbo.tblOrderComboComponent(OrderDetailId int NOT NULL,IdMenuItem int NOT NULL,MenuItemNameSnapshot nvarchar(200) NOT NULL,
  QuantityPerCombo int NOT NULL,UnitCostSnapshot decimal(10,0) NULL,
  CONSTRAINT PK_tblOrderComboComponent PRIMARY KEY(OrderDetailId,IdMenuItem),
  CONSTRAINT FK_tblOrderComboComponent_Detail FOREIGN KEY(OrderDetailId) REFERENCES dbo.tblOrder_detail(Id),
  CONSTRAINT FK_tblOrderComboComponent_Menu FOREIGN KEY(IdMenuItem) REFERENCES dbo.tblMenuItem(IdMenuItem),
  CONSTRAINT CK_tblOrderComboComponent_Quantity CHECK(QuantityPerCombo>0),
  CONSTRAINT CK_tblOrderComboComponent_Cost CHECK(UnitCostSnapshot IS NULL OR UnitCostSnapshot>=0));
 CREATE INDEX IX_tblOrderComboComponent_IdMenuItem ON dbo.tblOrderComboComponent(IdMenuItem);
 ALTER TABLE dbo.tblOrder_detail ADD ComboNameSnapshot nvarchar(200) NULL;
 ALTER TABLE dbo.tblOrder_detail WITH CHECK ADD CONSTRAINT FK_tblOrder_detail_Combo FOREIGN KEY(IdCombo) REFERENCES dbo.tblCombo(IdCombo);
 CREATE INDEX IX_tblOrder_detail_IdCombo ON dbo.tblOrder_detail(IdCombo);
 ALTER TABLE dbo.tblPromotion ADD ProductScope tinyint NOT NULL CONSTRAINT DF_tblPromotion_ProductScope DEFAULT(1) WITH VALUES;
 ALTER TABLE dbo.tblOrderPromotion ADD ProductScopeSnapshot tinyint NOT NULL CONSTRAINT DF_tblOrderPromotion_ProductScope DEFAULT(1) WITH VALUES;
 EXEC(N'ALTER TABLE dbo.tblPromotion WITH CHECK ADD CONSTRAINT CK_tblPromotion_ProductScope CHECK(ProductScope IN(1,2,3)); ALTER TABLE dbo.tblOrderPromotion WITH CHECK ADD CONSTRAINT CK_tblOrderPromotion_ProductScope CHECK(ProductScopeSnapshot IN(1,2,3));');
 -- A legacy invalid detail is preserved; never add an untrusted/disabled constraint.
 IF NOT EXISTS(SELECT 1 FROM dbo.tblOrder_detail WHERE (IdMenuItem IS NULL AND IdCombo IS NULL) OR (IdMenuItem IS NOT NULL AND IdCombo IS NOT NULL))
  ALTER TABLE dbo.tblOrder_detail WITH CHECK ADD CONSTRAINT CK_tblOrder_detail_Product CHECK((IdMenuItem IS NOT NULL AND IdCombo IS NULL) OR (IdMenuItem IS NULL AND IdCombo IS NOT NULL));
 IF @orders<>(SELECT COUNT_BIG(*) FROM dbo.tblOrder_detail) OR @promos<>(SELECT COUNT_BIG(*) FROM dbo.tblPromotion)
  THROW 51003,'Row count changed',1;
 EXEC(N'IF EXISTS(SELECT 1 FROM dbo.tblPromotion WHERE ProductScope<>1) OR EXISTS(SELECT 1 FROM dbo.tblOrderPromotion WHERE ProductScopeSnapshot<>1) THROW 51004,''Legacy scope mismatch'',1;');
 IF (SELECT COUNT(*) FROM sys.tables WHERE schema_id=SCHEMA_ID('dbo') AND name IN('tblCombo','tblComboItem','tblComboBranch','tblOrderComboComponent'))<>4
  THROW 51005,'Missing new table',1;
 COMMIT TRANSACTION;
 SELECT 'COMMITTED' AS Result,@orders AS PreservedDetailCount,@promos AS PreservedPromotionCount;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
