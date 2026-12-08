using System.Runtime.CompilerServices;
using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KD_Restaurant.Services;

public static class TenderStore
{
    private static readonly ConditionalWeakTable<KDContext, Task<bool>> Cache = new();
    public static Task<bool> AvailableAsync(KDContext db) => Cache.GetValue(db, InspectAsync);
    private static async Task<bool> InspectAsync(KDContext db)
    {
        if (!db.Database.IsRelational()) return true;
        if (!db.Database.IsSqlServer()) return false;
        var connection = db.Database.GetDbConnection(); var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened) await db.Database.OpenConnectionAsync();
        try
        {
            await using var command = connection.CreateCommand(); command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            // Metadata only. No optimistic fallback to querying an undeployed table.
            command.CommandText = """
SELECT HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'VIEW DEFINITION');
SELECT t.name,c.name,TYPE_NAME(c.system_type_id),c.is_nullable,c.max_length,c.is_identity
FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id
WHERE s.name=N'dbo' AND t.name IN(N'tblPaymentTender',N'tblPaymentMethodAdjustment');
SELECT CASE WHEN EXISTS(SELECT 1 FROM sys.foreign_keys f
 WHERE f.parent_object_id=OBJECT_ID(N'dbo.tblPaymentMethodAdjustment') AND f.referenced_object_id=OBJECT_ID(N'dbo.tblPaymentTender')
 AND f.is_disabled=0 AND f.is_not_trusted=0 AND f.delete_referential_action=0
 AND (SELECT COUNT(*) FROM sys.foreign_key_columns k WHERE k.constraint_object_id=f.object_id)=2
 AND EXISTS(SELECT 1 FROM sys.foreign_key_columns k WHERE k.constraint_object_id=f.object_id AND COL_NAME(k.parent_object_id,k.parent_column_id)=N'PaymentId' AND COL_NAME(k.referenced_object_id,k.referenced_column_id)=N'Id')
 AND EXISTS(SELECT 1 FROM sys.foreign_key_columns k WHERE k.constraint_object_id=f.object_id AND COL_NAME(k.parent_object_id,k.parent_column_id)=N'IdOrder' AND COL_NAME(k.referenced_object_id,k.referenced_column_id)=N'IdOrder')) THEN 1 ELSE 0 END;
SELECT OBJECT_NAME(i.object_id),i.name,i.is_unique,STRING_AGG(CONVERT(nvarchar(max),c.name),N',') WITHIN GROUP(ORDER BY k.key_ordinal)
FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal>0
JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
WHERE i.object_id IN(OBJECT_ID(N'dbo.tblPaymentTender'),OBJECT_ID(N'dbo.tblPaymentMethodAdjustment')) AND i.is_disabled=0 AND i.has_filter=0
GROUP BY i.object_id,i.name,i.is_unique;
""";
            var columns = new Dictionary<(string Table,string Column),(string Type,bool Nullable,short Length,bool Identity)>();
            await using var reader = await command.ExecuteReaderAsync();
            if(!await reader.ReadAsync() || reader.IsDBNull(0) || Convert.ToInt32(reader.GetValue(0))!=1)
                throw new InvalidOperationException("Không đủ quyền đọc metadata để xác minh nghĩa vụ từng khoản thu. Không được giả định bảng chưa tồn tại.");
            await reader.NextResultAsync();
            while(await reader.ReadAsync()) columns[(reader.GetString(0),reader.GetString(1))]=(reader.GetString(2),reader.GetBoolean(3),reader.GetInt16(4),reader.GetBoolean(5));
            if (columns.Count==0) return false;
            await reader.NextResultAsync();
            if(!await reader.ReadAsync() || reader.GetInt32(0)!=1)
                throw new InvalidOperationException("Thiếu khóa ngoại kép bảo toàn PaymentId/OrderId của audit. Cần đồng bộ schema trước khi dùng khoản thu.");
            foreach(var type in new[]{typeof(tblPaymentTender),typeof(tblPaymentMethodAdjustment)})
            {
                var entity=db.Model.FindEntityType(type)!;var table=entity.GetTableName()!;
                var store=Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(table,entity.GetSchema());
                foreach(var property in entity.GetProperties())
                {
                    var expected=property.GetRelationalTypeMapping().StoreType.Split('(')[0];if(expected=="rowversion")expected="timestamp";
                    if(!columns.TryGetValue((table,property.GetColumnName(store)!),out var actual) || actual.Type!=expected || actual.Nullable!=property.IsNullable || actual.Identity ||
                        (property.GetMaxLength() is int length && actual.Length!=length*(expected=="nvarchar"?2:1)))
                        throw new InvalidOperationException("Schema từng khoản thu đang thiếu/khác model. Dừng thao tác và review riêng; không bỏ qua nghĩa vụ tài chính.");
                }
            }
            await reader.NextResultAsync();
            var indexes=new Dictionary<(string Table,string Name),(bool Unique,string Columns)>();
            while(await reader.ReadAsync()) indexes[(reader.GetString(0),reader.GetString(1))]=(reader.GetBoolean(2),reader.GetString(3));
            foreach(var type in new[]{typeof(tblPaymentTender),typeof(tblPaymentMethodAdjustment)})
            {
                var entity=db.Model.FindEntityType(type)!;var table=entity.GetTableName()!;
                foreach(var index in entity.GetIndexes())
                    if(!indexes.TryGetValue((table,index.GetDatabaseName()!),out var actual)||actual.Unique!=index.IsUnique||actual.Columns!=string.Join(",",index.Properties.Select(p=>p.Name)))
                        throw new InvalidOperationException("Index khoản thu/audit thiếu hoặc không đúng. Dừng thao tác; không bỏ qua kiểm tra chống trùng.");
                foreach(var key in entity.GetKeys())
                    if(!indexes.TryGetValue((table,key.GetName()!),out var actual)||!actual.Unique||actual.Columns!=string.Join(",",key.Properties.Select(p=>p.Name)))
                        throw new InvalidOperationException("PK/unique key khoản thu/audit không khớp model. Cần review schema.");
            }
            return true;
        }
        finally { if (opened) await db.Database.CloseConnectionAsync(); }
    }
    public static bool Occupies(TenderState state) => state is not (TenderState.Failed or TenderState.Cancelled);
    public static bool Matches(tblPaymentTender p, tblOrder o) => Enum.IsDefined(p.State) && Enum.IsDefined(p.Method) && p.IsTest && !p.IsDisputed && p.RefundedAtUtc == null && p.Amount > 0 && p.PayableSnapshot == o.PayableAmount &&
        p.GoodsSnapshot == o.TotalAmount && p.PromotionSnapshot == o.PromotionDiscountAmount && p.RedeemSnapshot == o.RedeemAmount.GetValueOrDefault() && p.PointsSnapshot == o.PointsRedeemed.GetValueOrDefault();
    public static async Task<bool> HasObligationAsync(KDContext db, int id) => await AvailableAsync(db) &&
        await db.PaymentTenders.AnyAsync(p => p.IdOrder == id && p.State != TenderState.Failed && p.State != TenderState.Cancelled);
}
