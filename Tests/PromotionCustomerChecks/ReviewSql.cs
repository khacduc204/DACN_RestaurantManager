using KD_Restaurant.Models;
using KD_Restaurant.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

internal static class ReviewSql
{
    internal static string Body(KDContext db)
    {
        var operations = new AddPromotionPerCustomerUsage().UpOperations;
        if (operations.Count != 6 || operations.OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.CreateTableOperation>().Any(o => o.Name != "tblPromotionUsage") ||
            operations.Any(o => o is Microsoft.EntityFrameworkCore.Migrations.Operations.DropTableOperation or Microsoft.EntityFrameworkCore.Migrations.Operations.AlterColumnOperation))
            throw new Exception("Unexpected migration scope");
        // SQL Server binds an existing table's new column before an entire batch runs.
        // Compile each fixed EF DDL command separately, inheriting the SAME transaction;
        // no GO, request input, database-name interpolation or transaction boundary here.
        return string.Join("\n", db.GetService<IMigrationsSqlGenerator>().Generate(operations, db.GetService<IDesignTimeModel>().Model)
            .Select(c => System.Text.RegularExpressions.Regex.Replace(c.CommandText, @"(?<!\.)\[(tblPromotion|tblPromotionUsage|tblCustomer|tblOrder)\]", "[dbo].[$1]"))
            .Select(sql => "EXEC sys.sp_executesql N'" + sql.Replace("'", "''") + "';"));
    }
    public static void Write()
    {
        using var db = new KDContext(new DbContextOptionsBuilder<KDContext>()
            .UseSqlServer("Server=review.invalid;Database=NeverConnect;Integrated Security=True").Options);
        var body = Body(db);
        var script = """
-- REVIEW ONLY. Generated from AddPromotionPerCustomerUsage.UpOperations, not migration history.
-- Requires separate owner approval, a verified backup and a coordinated application deployment.
-- No legacy backfill; MaxUsesPerCustomer starts NULL. No rollback deleting usage history.
-- Fixed, migration-generated DDL commands compile separately inside the same transaction.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF @@TRANCOUNT <> 0 THROW 51000, N'An open transaction exists. Stop.', 1;
IF ISNULL(CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')),N'') COLLATE Latin1_General_100_BIN2 <> N'KHACDUC204\SQLEXPRESS'
   OR ISNULL(DB_NAME(),N'') COLLATE Latin1_General_100_BIN2 <> N'KD_Restaurant'
    THROW 51001, N'Incorrect server/database. Stop.', 1;
IF ISNULL(CONVERT(nvarchar(60), DATABASEPROPERTYEX(DB_NAME(),'Status')),N'') <> N'ONLINE'
   OR ISNULL(CONVERT(nvarchar(60), DATABASEPROPERTYEX(DB_NAME(),'Updateability')),N'') <> N'READ_WRITE'
    THROW 51002, N'Database is not ONLINE/READ_WRITE.', 1;
BEGIN TRY
    BEGIN TRANSACTION;
    IF OBJECT_ID(N'dbo.tblPromotionUsage') IS NOT NULL OR COL_LENGTH(N'dbo.tblPromotion',N'MaxUsesPerCustomer') IS NOT NULL
        THROW 51003, N'New objects already exist; review before rerunning.', 1;
    IF EXISTS (SELECT 1 FROM (VALUES (N'tblPromotion',N'IdPromotion'),(N'tblCustomer',N'IdCustomer'),(N'tblOrder',N'IdOrder')) v(t,c)
      WHERE NOT EXISTS (SELECT 1 FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id
        JOIN sys.columns c ON c.object_id=t.object_id JOIN sys.indexes i ON i.object_id=t.object_id AND i.is_primary_key=1
        JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.column_id=c.column_id
        WHERE s.name=N'dbo' AND t.name=v.t AND c.name=v.c AND c.system_type_id=56 AND c.is_nullable=0
          AND (SELECT COUNT(*) FROM sys.index_columns k WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal>0)=1))
        THROW 51004, N'Parent int NOT NULL single-column PK mismatch.', 1;
    IF EXISTS (SELECT 1 FROM sys.objects WHERE name IN
      (N'PK_tblPromotionUsage',N'FK_tblPromotionUsage_tblCustomer_IdCustomer',N'FK_tblPromotionUsage_tblOrder_IdOrder',N'FK_tblPromotionUsage_tblPromotion_IdPromotion',
       N'CK_tblPromotionUsage_State',N'CK_tblPromotionUsage_Time',N'CK_tblPromotion_MaxUsesPerCustomer'))
        THROW 51005, N'Constraint name collision.', 1;
    IF EXISTS (SELECT 1 FROM sys.triggers WHERE parent_class=0 AND is_disabled=0)
       OR EXISTS (SELECT 1 FROM sys.server_triggers WHERE is_disabled=0)
        THROW 51006, N'Enabled DDL trigger requires separate review.', 1;
    IF EXISTS (SELECT 1 FROM dbo.tblOrderPromotion p JOIN dbo.tblOrder o ON o.IdOrder=p.IdOrder JOIN dbo.tblMomoPayment m ON m.IdOrder=p.IdOrder
       WHERE m.State IN (0,3,4) OR (m.State=2 AND m.TransId IS NOT NULL) OR (m.State=1 AND o.PaymentTime IS NULL))
        THROW 51012, N'Legacy promotion payment is unresolved. Reconcile before coordinated deployment; do not backfill automatically.', 1;
""" + "\n" + body + "\n" + """
    IF COL_LENGTH(N'dbo.tblPromotion',N'MaxUsesPerCustomer') <> 4
       OR OBJECT_ID(N'dbo.tblPromotionUsage',N'U') IS NULL
        THROW 51007, N'Postflight table/column mismatch.', 1;
    IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id=OBJECT_ID(N'dbo.tblPromotionUsage') AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0) <> 3
        THROW 51008, N'Postflight foreign keys mismatch.', 1;
    IF (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.tblPromotionUsage') AND is_disabled=0 AND is_not_trusted=0) <> 2
       OR NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.tblPromotion') AND name=N'CK_tblPromotion_MaxUsesPerCustomer' AND is_disabled=0 AND is_not_trusted=0)
        THROW 51009, N'Postflight checks mismatch.', 1;
    IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.tblPromotionUsage') AND is_primary_key=0 AND index_id>0 AND is_disabled=0) <> 3
       OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.tblPromotionUsage') AND is_primary_key=1)
        THROW 51010, N'Postflight indexes mismatch.', 1;
    IF EXISTS (SELECT 1 FROM dbo.tblPromotionUsage)
        THROW 51011, N'Unexpected usage data; no backfill is authorized.', 1;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
""";
        if (System.Text.RegularExpressions.Regex.IsMatch(script, @"(?im)^\s*(GO\s*$|INSERT\b|DELETE\b|MERGE\b|DROP\b)") || script.Contains("__EFMigrationsHistory"))
            throw new Exception("Unsafe review script output");
        Directory.CreateDirectory("docs/sql");
        File.WriteAllText("docs/sql/KD_Restaurant_PromotionPerCustomerUsage_Review.sql", script, new System.Text.UTF8Encoding(false));
        Console.WriteLine("Review SQL generated without opening a database connection.");
    }
}
