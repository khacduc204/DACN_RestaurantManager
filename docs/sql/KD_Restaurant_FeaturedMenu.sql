-- Local demo. Verify COPY_ONLY backup first. Only seed on initial installation.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET QUOTED_IDENTIFIER ON;
SET NUMERIC_ROUNDABORT OFF;
SET LOCK_TIMEOUT 7000;
IF DB_NAME()<>N'KD_Restaurant' OR CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS'
 OR @@TRANCOUNT<>0 THROW 51000,'Wrong target or active transaction',1;
BEGIN TRY
 BEGIN TRANSACTION;
 DECLARE @obj int=OBJECT_ID(N'dbo.tblMenuItem','U'), @first bit=0, @lock int;
 EXEC @lock=sys.sp_getapplock @Resource='KD.FeaturedMenu',@LockMode='Exclusive',@LockOwner='Transaction';
 IF @lock<0 OR @obj IS NULL THROW 51001,'Table unavailable',1;
 IF COL_LENGTH('dbo.tblMenuItem','IsFeatured') IS NULL AND COL_LENGTH('dbo.tblMenuItem','FeaturedOrder') IS NULL
 BEGIN
    ALTER TABLE dbo.tblMenuItem ADD IsFeatured bit NOT NULL CONSTRAINT DF_tblMenuItem_IsFeatured DEFAULT (0), FeaturedOrder int NULL;
    EXEC(N'ALTER TABLE dbo.tblMenuItem WITH CHECK ADD CONSTRAINT CK_tblMenuItem_Featured
      CHECK ((IsFeatured=0 AND FeaturedOrder IS NULL) OR
             (IsFeatured=1 AND IsActive=1 AND FeaturedOrder IS NOT NULL AND FeaturedOrder BETWEEN 1 AND 6));');
    EXEC(N'CREATE UNIQUE INDEX UX_tblMenuItem_FeaturedOrder ON dbo.tblMenuItem(FeaturedOrder) WHERE FeaturedOrder IS NOT NULL;');
    EXEC(N'UPDATE m SET IsFeatured=1, FeaturedOrder=s.pos
      FROM dbo.tblMenuItem m JOIN dbo.tblMenuCategory c ON c.IdCategory=m.IdCategory
      JOIN (VALUES (1,''bo-bulgogi-xao-hanh'',''mon-chinh''),(2,''com-chien-kimchi'',''mon-chinh''),
       (3,''ga-xao-bap-cai-dakgalbi'',''mon-chinh''),(4,''banh-gao-cay'',''mon-phu''),
       (5,''tra-dao'',''do-uong''),(6,''bingsu-xoai'',''trang-mieng'')) s(pos,slug,cat)
       ON s.slug=m.Alias AND s.cat=c.Alias WHERE m.IsActive=1 AND c.IsActive=1;
       IF @@ROWCOUNT<>6 THROW 51002,''Unexpected seed catalog'',1;');
    SET @first=1;
 END;
 IF NOT EXISTS(SELECT 1 FROM sys.columns c JOIN sys.default_constraints d ON d.object_id=c.default_object_id
    WHERE c.object_id=@obj AND c.name='IsFeatured' AND c.system_type_id=104 AND c.is_nullable=0 AND d.name='DF_tblMenuItem_IsFeatured' AND d.definition IN ('(0)','((0))'))
 OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=@obj AND name='FeaturedOrder' AND system_type_id=56 AND is_nullable=1)
 OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=@obj AND name='CK_tblMenuItem_Featured' AND is_disabled=0 AND is_not_trusted=0)
 OR NOT EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
    WHERE i.object_id=@obj AND i.name='UX_tblMenuItem_FeaturedOrder' AND i.is_disabled=0 AND i.is_unique=1
      AND i.filter_definition='([FeaturedOrder] IS NOT NULL)' AND k.key_ordinal=1 AND COL_NAME(@obj,k.column_id)='FeaturedOrder'
      AND NOT EXISTS(SELECT 1 FROM sys.index_columns z WHERE z.object_id=@obj AND z.index_id=i.index_id AND z.key_ordinal>1))
 THROW 51003,'Incomplete featured menu schema',1;
 COMMIT;
 SELECT @first AS Installed;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
