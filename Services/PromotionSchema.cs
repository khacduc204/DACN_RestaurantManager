using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KD_Restaurant.Services;

public sealed record PromotionSchemaStatus(bool Ready, IReadOnlyList<string> Issues);
public sealed class PromotionSchemaUnavailableException() : InvalidOperationException(PromotionSchema.UnavailableMessage);

public static class PromotionSchema
{
    public const string UnavailableMessage = "Khuyến mãi chưa sẵn sàng: cấu trúc giới hạn và lịch sử sử dụng chưa được xác minh đầy đủ. " +
        "Chưa thể áp dụng, thay đổi hoặc thanh toán đơn có khuyến mãi. Đơn không dùng khuyến mãi vẫn có thể thanh toán theo quy trình hiện tại.";
    // Context/request lifetime only: a later request must observe a reviewed schema deployment.
    private static readonly ConditionalWeakTable<KDContext, Task<PromotionSchemaStatus>> Cache = new();
    public static Task<PromotionSchemaStatus> ReadAsync(KDContext db) => Cache.GetValue(db, InspectAsync);
    public static async Task RequireAsync(KDContext db)
    {
        if (!(await ReadAsync(db)).Ready) throw new PromotionSchemaUnavailableException();
    }
    private static async Task<PromotionSchemaStatus> InspectAsync(KDContext db)
    {
        if (!db.Database.IsRelational()) return new(true, Array.Empty<string>()); // isolated model-backed fixtures
        if (!db.Database.IsSqlServer()) return new(false, ["Unsupported relational provider for SQL Server schema verification"]);
        var connection = db.Database.GetDbConnection(); var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened) await db.Database.OpenConnectionAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = """
SELECT N'dbo.'+v.TableName+N'.'+v.ColumnName AS Issue
FROM (VALUES
 (N'tblPromotion',N'MaxUsesPerCustomer',56,1,4,0),
 (N'tblPromotion',N'MaxTotalUses',56,1,4,0),
 (N'tblPromotionUsage',N'IdOrder',56,0,4,0), (N'tblPromotionUsage',N'IdPromotion',56,0,4,0),
 (N'tblPromotionUsage',N'IdCustomer',56,0,4,0), (N'tblPromotionUsage',N'State',48,0,1,0),
 (N'tblPromotionUsage',N'CreatedAtUtc',42,0,8,7), (N'tblPromotionUsage',N'UpdatedAtUtc',42,0,8,7)
) v(TableName,ColumnName,TypeId,Nullable,MaxLength,Scale)
WHERE NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.'+v.TableName,N'U') AND c.name=v.ColumnName
 AND c.system_type_id=v.TypeId AND c.is_nullable=v.Nullable AND c.max_length=v.MaxLength AND c.is_identity=0 AND c.default_object_id=0 AND (v.TypeId<>42 OR c.scale=v.Scale))
UNION ALL SELECT N'dbo.'+v.TableName FROM (VALUES(N'tblPromotion'),(N'tblPromotionBranch'),(N'tblOrderPromotion'),(N'tblPromotionUsage')) v(TableName)
 WHERE OBJECT_ID(N'dbo.'+v.TableName,N'U') IS NULL
UNION ALL SELECT N'dbo.'+v.t+N'.'+v.c FROM (VALUES(N'tblPromotion',N'OrderTypeScope'),(N'tblOrderPromotion',N'OrderTypeScopeSnapshot')) v(t,c)
 WHERE NOT EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.'+v.t) AND c.name=v.c AND c.system_type_id=48 AND c.is_nullable=0 AND c.default_object_id<>0)
UNION ALL SELECT N'PK_tblPromotionUsage' WHERE NOT EXISTS (
 SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.tblPromotionUsage') AND i.is_primary_key=1 AND i.is_disabled=0
 AND (SELECT COUNT(*) FROM sys.index_columns k WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal>0)=2
 AND EXISTS(SELECT 1 FROM sys.index_columns k JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1 AND c.name=N'IdOrder')
 AND EXISTS(SELECT 1 FROM sys.index_columns k JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=2 AND c.name=N'IdPromotion'))
UNION ALL SELECT v.Name FROM (VALUES
 (N'FK_tblPromotionUsage_tblOrder_IdOrder',N'IdOrder',N'tblOrder',N'IdOrder'),
 (N'FK_tblPromotionUsage_tblPromotion_IdPromotion',N'IdPromotion',N'tblPromotion',N'IdPromotion'),
 (N'FK_tblPromotionUsage_tblCustomer_IdCustomer',N'IdCustomer',N'tblCustomer',N'IdCustomer')) v(Name,ColumnName,PrincipalTable,PrincipalColumn)
 WHERE NOT EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.tblPromotionUsage') AND f.name=v.Name AND f.referenced_object_id=OBJECT_ID(N'dbo.'+v.PrincipalTable)
 AND f.is_disabled=0 AND f.is_not_trusted=0 AND f.delete_referential_action=0 AND f.update_referential_action=0
 AND COL_NAME(k.parent_object_id,k.parent_column_id)=v.ColumnName AND COL_NAME(k.referenced_object_id,k.referenced_column_id)=v.PrincipalColumn
 AND (SELECT COUNT(*) FROM sys.foreign_key_columns x WHERE x.constraint_object_id=f.object_id)=1)
UNION ALL SELECT v.Name FROM (VALUES (N'tblPromotion',N'CK_tblPromotion_MaxUsesPerCustomer'),
 (N'tblPromotion',N'CK_tblPromotion_MaxTotalUses'),(N'tblPromotionUsage',N'CK_tblPromotionUsage_State'),(N'tblPromotionUsage',N'CK_tblPromotionUsage_Time')) v(TableName,Name)
 WHERE NOT EXISTS(SELECT 1 FROM sys.check_constraints c WHERE c.parent_object_id=OBJECT_ID(N'dbo.'+v.TableName) AND c.name=v.Name AND c.is_disabled=0 AND c.is_not_trusted=0)
UNION ALL SELECT v.Name FROM (VALUES
 (N'IX_tblPromotionUsage_IdCustomer',0,N'IdCustomer',NULL,NULL),
 (N'IX_tblPromotionUsage_IdOrder',1,N'IdOrder',NULL,NULL),
 (N'IX_tblPromotionUsage_IdPromotion_IdCustomer_State',0,N'IdPromotion',N'IdCustomer',N'State')) v(Name,IsUnique,FirstColumn,SecondColumn,ThirdColumn)
 WHERE NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.tblPromotionUsage') AND i.name=v.Name AND i.is_unique=v.IsUnique AND i.is_disabled=0
 AND (i.has_filter=0 AND v.IsUnique=0 OR i.has_filter=1 AND v.IsUnique=1)
 AND (SELECT COUNT(*) FROM sys.index_columns k WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal>0)=CASE WHEN v.ThirdColumn IS NULL THEN 1 ELSE 3 END
 AND EXISTS(SELECT 1 FROM sys.index_columns k WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1 AND COL_NAME(k.object_id,k.column_id)=v.FirstColumn)
 AND (v.SecondColumn IS NULL OR EXISTS(SELECT 1 FROM sys.index_columns k WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=2 AND COL_NAME(k.object_id,k.column_id)=v.SecondColumn))
 AND (v.ThirdColumn IS NULL OR EXISTS(SELECT 1 FROM sys.index_columns k WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=3 AND COL_NAME(k.object_id,k.column_id)=v.ThirdColumn)));
SELECT c.name,c.definition FROM sys.check_constraints c WHERE c.name IN(N'CK_tblPromotion_MaxUsesPerCustomer',N'CK_tblPromotion_MaxTotalUses',N'CK_tblPromotionUsage_State',N'CK_tblPromotionUsage_Time')
 AND c.parent_object_id IN(OBJECT_ID(N'dbo.tblPromotion'),OBJECT_ID(N'dbo.tblPromotionUsage'))
UNION ALL SELECT i.name,i.filter_definition FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.tblPromotionUsage') AND i.name=N'IX_tblPromotionUsage_IdOrder';
""";
            var issues = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) issues.Add(reader.GetString(0));
            await reader.NextResultAsync();
            var definitions = new Dictionary<string,string[]> {
                ["CK_tblPromotion_MaxUsesPerCustomer"] = ["maxusespercustomerisnullormaxusespercustomer>0"],
                ["CK_tblPromotion_MaxTotalUses"] = ["maxtotalusesisnullormaxtotaluses>0"],
                ["CK_tblPromotionUsage_State"] = ["statein0,1,2", "state=2orstate=1orstate=0", "state=0orstate=1orstate=2"],
                ["CK_tblPromotionUsage_Time"] = ["updatedatutc>=createdatutc"],
                ["IX_tblPromotionUsage_IdOrder"] = ["state<2"]
            };
            while (await reader.ReadAsync())
            {
                var name = reader.GetString(0);
                var normalized = reader.IsDBNull(1) ? "" : Regex.Replace(reader.GetString(1).ToLowerInvariant(), @"[\s\[\]\(\)]", "");
                if (!definitions[name].Contains(normalized)) issues.Add(name+" definition");
            }
            return new(issues.Count == 0, issues.Distinct().ToArray());
        }
        finally { if (opened) await db.Database.CloseConnectionAsync(); }
    }
}
