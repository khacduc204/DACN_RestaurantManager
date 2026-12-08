using KD_Restaurant.Models;
using KD_Restaurant.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

internal static class FinalReviewSql
{
    internal static List<MigrationOperation> TenderOperations(KDContext db)
    {
        var model=db.GetService<IDesignTimeModel>().Model;
        return db.GetService<IMigrationsModelDiffer>().GetDifferences(null,model.GetRelationalModel()).Where(o=>
            o is CreateTableOperation t && t.Name is "tblPaymentTender" or "tblPaymentMethodAdjustment" ||
            o is CreateIndexOperation i && i.Table is "tblPaymentTender" or "tblPaymentMethodAdjustment").ToList();
    }
    internal static List<MigrationOperation> PromotionOperations()
    {
        var operations=new AddPromotionPerCustomerUsage().UpOperations.ToList();
        operations.AddRange(new AddPromotionTotalLimitAndTenderAuditIntegrity().UpOperations.Where(o=>o is AddColumnOperation or AddCheckConstraintOperation));
        if(operations.Count!=8)throw new Exception("Unexpected promotion operation scope");return operations;
    }
    internal static string Body(KDContext db,IEnumerable<MigrationOperation> operations)=>string.Join("\n",db.GetService<IMigrationsSqlGenerator>().Generate(operations.ToList(),db.GetService<IDesignTimeModel>().Model).Select(c=>
        "EXEC sys.sp_executesql N'"+System.Text.RegularExpressions.Regex.Replace(c.CommandText,@"(?<!\.)\[(tblPromotion|tblPromotionUsage|tblOrder|tblCustomer|tblUser|tblPaymentTender|tblPaymentMethodAdjustment)\]","[dbo].[$1]").Replace("'","''")+"';"));
    public static void Write()
    {
        using var db=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer("Server=never-connect.invalid;Database=Review;Integrated Security=True").Options);
        WriteScript(db,false,PromotionOperations(),"docs/sql/KD_Restaurant_PromotionFullQuota_FinalReview.sql");
        WriteScript(db,true,TenderOperations(db),"docs/sql/KD_Restaurant_DemoTenderIntegrity_FinalReview.sql");
        Console.WriteLine("Generated two final review scripts offline, no connection/history/migration execution.");
    }
    private static void WriteScript(KDContext db,bool demo,List<MigrationOperation> operations,string path)
    {
        var target=demo?"N'REVIEW_REQUIRED'":"N'KD_Restaurant'";
        var server=demo?"N'REVIEW_REQUIRED'":"N'KHACDUC204\\SQLEXPRESS'";
        var guard=demo?"IF DB_NAME() NOT LIKE N'KD[_]Demo[_]Isolated[_]%' THROW 51302,N'Isolated demo only.',1;":"";
        var tables=demo?new[]{"tblPaymentTender","tblPaymentMethodAdjustment"}:new[]{"tblPromotionUsage"};
        var collisions=string.Join(",",operations.OfType<CreateTableOperation>().SelectMany(t=>t.ForeignKeys.Select(f=>f.Name).Concat(t.CheckConstraints.Select(c=>c.Name)).Concat(t.UniqueConstraints.Select(u=>u.Name)).Append(t.PrimaryKey!.Name)).Concat(operations.OfType<AddCheckConstraintOperation>().Select(c=>c.Name)).Select(n=>"N'"+n+"'"));
        var absent=string.Join(" OR ",tables.Select(t=>"OBJECT_ID(N'dbo."+t+"') IS NOT NULL"))+(demo?"":" OR COL_LENGTH(N'dbo.tblPromotion',N'MaxUsesPerCustomer') IS NOT NULL OR COL_LENGTH(N'dbo.tblPromotion',N'MaxTotalUses') IS NOT NULL");
        var expectedFks=operations.OfType<CreateTableOperation>().Sum(t=>t.ForeignKeys.Count);var expectedChecks=operations.OfType<CreateTableOperation>().Sum(t=>t.CheckConstraints.Count)+operations.OfType<AddCheckConstraintOperation>().Count();
        var objectIds=string.Join(",",tables.Select(t=>"OBJECT_ID(N'dbo."+t+"')"));
        var parentTables=demo?"(N'tblOrder',N'IdOrder'),(N'tblUser',N'IdUser')":"(N'tblOrder',N'IdOrder'),(N'tblCustomer',N'IdCustomer'),(N'tblPromotion',N'IdPromotion')";
        var script=$"""
-- REVIEW ONLY. Final schema from EF model/migration operations; no history or backfill.
-- Separate approval and verified backup required. Not a replay of historical migrations.
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @ApprovedServer nvarchar(128)={server}, @ApprovedDatabase sysname={target};
IF @@TRANCOUNT<>0 THROW 51300,N'Open transaction. Stop.',1;
IF ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),N'') COLLATE Latin1_General_100_BIN2<>@ApprovedServer COLLATE Latin1_General_100_BIN2
 OR ISNULL(DB_NAME(),N'') COLLATE Latin1_General_100_BIN2<>@ApprovedDatabase COLLATE Latin1_General_100_BIN2 THROW 51301,N'Wrong server/database.',1;
{guard}
IF ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'')<>N'ONLINE'
 OR ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability')),N'')<>N'READ_WRITE' THROW 51303,N'Not ONLINE/READ_WRITE.',1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF {absent} THROW 51304,N'Object already exists; no replay or overwrite.',1;
 IF EXISTS(SELECT 1 FROM sys.objects WHERE name IN({collisions})) THROW 51305,N'Constraint name collision.',1;
 IF EXISTS(SELECT 1 FROM (VALUES {parentTables}) v(t,c) WHERE NOT EXISTS(
  SELECT 1 FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id
  JOIN sys.indexes i ON i.object_id=t.object_id AND i.is_primary_key=1 JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.column_id=c.column_id AND k.key_ordinal=1
  WHERE s.name=N'dbo' AND t.name=v.t AND c.name=v.c AND c.system_type_id=56 AND c.is_nullable=0
  AND (SELECT COUNT(*) FROM sys.index_columns x WHERE x.object_id=i.object_id AND x.index_id=i.index_id AND x.key_ordinal>0)=1)) THROW 51306,N'Parent PK mismatch.',1;
 IF EXISTS(SELECT 1 FROM sys.triggers WHERE parent_class=0 AND is_disabled=0) OR EXISTS(SELECT 1 FROM sys.server_triggers WHERE is_disabled=0) THROW 51307,N'DDL trigger needs review.',1;
""";
        if(!demo)script+="\n"+"""
 -- Additive deployment may retain a structurally verified legacy Pending snapshot.
 -- No Usage backfill: PromotionUsageService.OccupiedAsync conservatively counts this
 -- snapshot as occupied; existing payment guards keep the Order frozen/unpaid.
 -- Captured, contradictory or unattributed payments still require separate review.
 IF EXISTS(
  SELECT 1 FROM dbo.tblOrderPromotion p WITH(HOLDLOCK)
  JOIN dbo.tblOrder o WITH(HOLDLOCK) ON o.IdOrder=p.IdOrder
  JOIN dbo.tblMomoPayment m WITH(HOLDLOCK) ON m.IdOrder=p.IdOrder
  WHERE (m.State IN(0,3,4) OR (m.State=2 AND m.TransId IS NOT NULL) OR (m.State=1 AND o.PaymentTime IS NULL))
   AND CASE WHEN (
    m.State=0 AND m.TransId IS NULL AND m.ResultCode IS NULL AND m.CompletedAt IS NULL AND o.PaymentTime IS NULL
    AND o.IdCustomer IS NOT NULL AND o.TotalAmount IS NOT NULL AND o.RedeemAmount IS NOT NULL
    AND o.VoidedAtUtc IS NULL AND o.VoidedByUserId IS NULL AND o.VoidReason IS NULL
    AND p.ConfirmedAtUtc IS NOT NULL AND p.EligibleAmount=o.TotalAmount
    AND m.OrderTotal=o.TotalAmount AND m.RedeemAmount=o.RedeemAmount AND m.RedeemPoints=ISNULL(o.PointsRedeemed,0)
    AND m.Amount>0 AND m.Amount=CONVERT(bigint,o.TotalAmount)-p.DiscountAmount-o.RedeemAmount
    AND m.PaymentMethod=o.PaymentMethod
    AND EXISTS(SELECT 1 FROM dbo.tblBooking b JOIN dbo.tblCustomer c ON c.IdCustomer=b.IdCustomer
      JOIN dbo.tblUser u ON u.IdUser=c.IdUser WHERE b.IdBooking=o.IdBooking AND b.IdCustomer=o.IdCustomer
      AND c.IsActive=1 AND u.IsActive=1 AND (SELECT COUNT(*) FROM dbo.tblCustomer cc WHERE cc.IdUser=c.IdUser AND cc.IsActive=1)=1)
    AND o.TotalAmount=(SELECT SUM(CONVERT(bigint,d.Amount)) FROM dbo.tblOrder_detail d WHERE d.IdOrder=o.IdOrder)
    AND NOT EXISTS(SELECT 1 FROM dbo.tblOrder_detail d WHERE d.IdOrder=o.IdOrder AND
      (d.Amount IS NULL OR d.Quantity IS NULL OR d.Quantity<=0 OR d.PriceSale IS NULL OR d.Amount<>CONVERT(bigint,d.Quantity)*d.PriceSale))
   ) THEN 1 ELSE 0 END=0
 ) THROW 51308,N'Legacy promotion payment lacks consistent Pending/owner/snapshot evidence. Stop; no backfill.',1;
"""+"\n";
        script+="\n"+Body(db,operations)+$"""

 IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN({objectIds}) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)<>{expectedFks} THROW 51309,N'Postflight foreign keys mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN({objectIds}) AND is_primary_key=1 AND is_disabled=0)<>{tables.Length} THROW 51310,N'Postflight PK mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN({objectIds}) AND is_primary_key=0 AND is_unique_constraint=0 AND index_id>0 AND is_disabled=0)<>{operations.OfType<CreateIndexOperation>().Count()} THROW 51311,N'Postflight indexes mismatch.',1;
 IF (SELECT COUNT(*) FROM sys.check_constraints WHERE (parent_object_id IN({objectIds}) {(demo?"":"OR (parent_object_id=OBJECT_ID(N'dbo.tblPromotion') AND name IN(N'CK_tblPromotion_MaxUsesPerCustomer',N'CK_tblPromotion_MaxTotalUses'))")}) AND is_disabled=0 AND is_not_trusted=0)<>{expectedChecks} THROW 51312,N'Postflight CHECK mismatch.',1;
""";
        if(demo)script+="\n IF NOT EXISTS(SELECT 1 FROM sys.foreign_keys f WHERE f.name=N'FK_tblPaymentMethodAdjustment_tblPaymentTender_PaymentId_IdOrder' AND (SELECT COUNT(*) FROM sys.foreign_key_columns k WHERE k.constraint_object_id=f.object_id)=2) THROW 51313,N'Composite receipt/Order FK required.',1;\n";
        else script+="\n IF COL_LENGTH(N'dbo.tblPromotion',N'MaxTotalUses')<>4 OR COL_LENGTH(N'dbo.tblPromotion',N'MaxUsesPerCustomer')<>4 THROW 51314,N'Limit columns mismatch.',1;\n";
        script+="\n IF "+string.Join(" OR ",tables.Select(t=>"EXISTS(SELECT 1 FROM dbo."+t+")"))+" THROW 51315,N'Unexpected data; no backfill.',1;\n COMMIT;\nEND TRY\nBEGIN CATCH\n IF XACT_STATE()<>0 ROLLBACK;\n THROW;\nEND CATCH;\n";
        File.WriteAllText(path,script);
    }
}
