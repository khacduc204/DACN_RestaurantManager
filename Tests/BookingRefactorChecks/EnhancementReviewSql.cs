using KD_Restaurant.Models;
using KD_Restaurant.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

internal static class EnhancementReviewSql
{
    internal static string Body(KDContext db)
    {
        var operations=new AddDemoTendersAndMethodAudit().UpOperations;
        var tables=operations.OfType<CreateTableOperation>().ToArray();
        if(tables.Length!=2||!tables.Select(t=>t.Name).Order().SequenceEqual(new[]{"tblPaymentMethodAdjustment","tblPaymentTender"})||
            operations.Any(o=>o is not (CreateTableOperation or CreateIndexOperation)))throw new Exception("Unexpected migration scope; cannot generate review DDL");
        return string.Join("\n",db.GetService<IMigrationsSqlGenerator>().Generate(operations,db.GetService<IDesignTimeModel>().Model).Select(c=>
            "EXEC sys.sp_executesql N'"+System.Text.RegularExpressions.Regex.Replace(c.CommandText,@"(?<!\.)\[(tblPaymentTender|tblPaymentMethodAdjustment|tblOrder|tblUser)\]","[dbo].[$1]").Replace("'","''")+"';"));
    }
    public static void Write()
    {
        using var db=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer("Server=never-connect.invalid;Database=ReviewOnly;Integrated Security=True").Options);
        var ddl="""
-- REVIEW ONLY: AddDemoTendersAndMethodAudit.UpOperations. NO execution / history / backfill.
-- Intended for a separately approved, isolated demo database, NOT KD_Restaurant.
-- Fill these exact identity guards only after review/backup of the selected isolated target.
DECLARE @ApprovedServer nvarchar(128)=N'REVIEW_REQUIRED';
DECLARE @ApprovedDatabase sysname=N'REVIEW_REQUIRED';
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 THROW 51200,N'Existing transaction. Stop.',1;
IF ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),N'') COLLATE Latin1_General_100_BIN2<>@ApprovedServer COLLATE Latin1_General_100_BIN2
 OR DB_NAME() COLLATE Latin1_General_100_BIN2<>@ApprovedDatabase COLLATE Latin1_General_100_BIN2
 OR DB_NAME() NOT LIKE N'KD[_]Demo[_]Isolated[_]%'
 THROW 51201,N'Only an explicitly approved isolated demo target is permitted. Never production.',1;
IF CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))<>N'ONLINE'
 OR CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability'))<>N'READ_WRITE'
 THROW 51202,N'Target must be ONLINE / READ_WRITE.',1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF OBJECT_ID(N'dbo.tblPaymentTender') IS NOT NULL OR OBJECT_ID(N'dbo.tblPaymentMethodAdjustment') IS NOT NULL
  THROW 51203,N'Objects already exist. Stop; no replay.',1;
 IF EXISTS (SELECT 1 FROM (VALUES(N'tblOrder',N'IdOrder'),(N'tblUser',N'IdUser')) v(t,c)
  WHERE NOT EXISTS(SELECT 1 FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id
   JOIN sys.columns c ON c.object_id=t.object_id JOIN sys.indexes i ON i.object_id=t.object_id AND i.is_primary_key=1
   JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.column_id=c.column_id AND k.key_ordinal=1
   WHERE s.name=N'dbo' AND t.name=v.t AND c.name=v.c AND c.system_type_id=56 AND c.is_nullable=0
   AND (SELECT COUNT(*) FROM sys.index_columns x WHERE x.object_id=i.object_id AND x.index_id=i.index_id AND x.key_ordinal>0)=1))
  THROW 51204,N'Parent PK mismatch.',1;
 IF EXISTS(SELECT 1 FROM sys.triggers WHERE parent_class=0 AND is_disabled=0)
  OR EXISTS(SELECT 1 FROM sys.server_triggers WHERE is_disabled=0)
  THROW 51205,N'DDL trigger requires separate review.',1;
"""+"\n"+Body(db)+"\n"+"""
 IF OBJECT_ID(N'dbo.tblPaymentTender',N'U') IS NULL OR OBJECT_ID(N'dbo.tblPaymentMethodAdjustment',N'U') IS NULL
  THROW 51206,N'Postflight tables missing.',1;
 IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblPaymentTender'),OBJECT_ID(N'dbo.tblPaymentMethodAdjustment')) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)<>5
  THROW 51207,N'Postflight foreign keys mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblPaymentTender'),OBJECT_ID(N'dbo.tblPaymentMethodAdjustment')) AND is_disabled=0 AND is_not_trusted=0)<>4
  THROW 51208,N'Postflight check constraints mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID(N'dbo.tblPaymentTender'),OBJECT_ID(N'dbo.tblPaymentMethodAdjustment')) AND is_primary_key=1 AND is_disabled=0)<>2
  THROW 51209,N'Postflight primary keys mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID(N'dbo.tblPaymentTender'),OBJECT_ID(N'dbo.tblPaymentMethodAdjustment')) AND is_primary_key=0 AND index_id>0 AND is_disabled=0)<>8
  THROW 51211,N'Postflight secondary indexes mismatch.',1;
 IF EXISTS(SELECT 1 FROM dbo.tblPaymentTender) OR EXISTS(SELECT 1 FROM dbo.tblPaymentMethodAdjustment)
  THROW 51210,N'Unexpected data; no backfill authorized.',1;
 COMMIT;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
""";
        File.WriteAllText("docs/sql/KD_Restaurant_DemoTendersAndMethodAudit_Review.sql",ddl);
        Console.WriteLine("Wrote review-only isolated-demo DDL from new migration. No connection opened.");
    }
}
