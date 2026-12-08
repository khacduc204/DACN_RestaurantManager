using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace KD_Restaurant.Services;

public static class PaymentLedgerStore
{
    public static Task<bool> AvailableAsync(KDContext db)=>PaymentSchemaVerificationCache.VerifyAsync(db,nameof(PaymentLedgerStore),InspectAsync);
    public static bool Available(KDContext db)=>AvailableAsync(db).GetAwaiter().GetResult();
    private static async Task<bool> InspectAsync(KDContext db)
    {
        if(!db.Database.IsRelational())return true;
        if(!db.Database.IsSqlServer())throw new InvalidOperationException("Ledger requires supported SQL Server schema.");
        var connection=db.Database.GetDbConnection();var opened=connection.State!=System.Data.ConnectionState.Open;
        if(opened)await db.Database.OpenConnectionAsync();
        try
        {
            await using var command=connection.CreateCommand();command.CommandTimeout=10;command.Transaction=db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText="SELECT HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'VIEW DEFINITION'); SELECT COUNT(*) FROM sys.tables WHERE schema_id=SCHEMA_ID(N'dbo') AND name IN(N'tblOrderPayment',N'tblOrderPaymentAdjustment');";
            int count;
            await using(var reader=await command.ExecuteReaderAsync())
            {
                await reader.ReadAsync();
                if(reader.IsDBNull(0)||Convert.ToInt32(reader.GetValue(0))!=1)throw new InvalidOperationException("Cannot verify ledger metadata.");
                await reader.NextResultAsync();await reader.ReadAsync();count=reader.GetInt32(0);
            }
            if(count==0)return false;
            if(count!=2)throw new InvalidOperationException("Partial ledger schema; no legacy fallback permitted.");
            command.CommandText="""
DECLARE @first int=OBJECT_ID(N'dbo.tblOrderPayment',N'U'), @second int=OBJECT_ID(N'dbo.tblOrderPaymentAdjustment',N'U');
SELECT CASE WHEN c.object_id=@first THEN N'tblOrderPayment' ELSE N'tblOrderPaymentAdjustment' END,c.name,TYPE_NAME(c.system_type_id),c.is_nullable,c.max_length,c.scale,c.is_identity
FROM sys.columns c
WHERE c.object_id IN(@first,@second) OPTION(MAXDOP 1);
SELECT CASE WHEN i.object_id=@first THEN N'tblOrderPayment' ELSE N'tblOrderPaymentAdjustment' END,i.name,i.is_unique,c.name,ic.key_ordinal,i.is_disabled,i.filter_definition
FROM sys.indexes i
JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
JOIN sys.columns c ON c.object_id=i.object_id AND c.column_id=ic.column_id
WHERE i.object_id IN(@first,@second) AND ic.key_ordinal>0 OPTION(MAXDOP 1);
SELECT CASE WHEN cc.parent_object_id=@first THEN N'tblOrderPayment' ELSE N'tblOrderPaymentAdjustment' END,cc.name,cc.is_disabled,cc.is_not_trusted
FROM sys.check_constraints cc
WHERE cc.parent_object_id IN(@first,@second) OPTION(MAXDOP 1);
SELECT CASE WHEN f.parent_object_id=@first THEN N'tblOrderPayment' ELSE N'tblOrderPaymentAdjustment' END,f.name,f.is_disabled,f.is_not_trusted,f.delete_referential_action
FROM sys.foreign_keys f
WHERE f.parent_object_id IN(@first,@second) OPTION(MAXDOP 1);
""";
            var columns=new Dictionary<(string,string),(string Type,bool Nullable,int Length,int Scale,bool Identity)>();
            var indexes=new Dictionary<(string,string),(bool Unique,SortedDictionary<int,string> Columns)>();
            var checks=new HashSet<(string,string)>();var foreignKeys=new HashSet<(string,string)>();
            await using(var r=await command.ExecuteReaderAsync())
            {
                while(await r.ReadAsync())columns[(r.GetString(0),r.GetString(1))]=(r.GetString(2),r.GetBoolean(3),r.GetInt16(4),r.GetByte(5),r.GetBoolean(6));
                await r.NextResultAsync();while(await r.ReadAsync())
                {
                    if(r.GetBoolean(5)||!r.IsDBNull(6))throw new InvalidOperationException("Ledger index disabled or unexpected filter.");
                    var key=(r.GetString(0),r.GetString(1));if(!indexes.TryGetValue(key,out var index))indexes[key]=index=(r.GetBoolean(2),new());
                    index.Columns[Convert.ToInt32(r.GetValue(4))]=r.GetString(3);
                }
                await r.NextResultAsync();while(await r.ReadAsync()){if(r.GetBoolean(2)||r.GetBoolean(3))throw new InvalidOperationException("Ledger CHECK not trusted/enabled.");checks.Add((r.GetString(0),r.GetString(1)));}
                await r.NextResultAsync();while(await r.ReadAsync()){if(r.GetBoolean(2)||r.GetBoolean(3)||Convert.ToInt32(r.GetValue(4))!=0)throw new InvalidOperationException("Ledger FK not trusted/NO ACTION.");foreignKeys.Add((r.GetString(0),r.GetString(1)));}
            }
            foreach(var clr in new[]{typeof(OrderPayment),typeof(OrderPaymentAdjustment)})
            {
                var entity=db.GetService<IDesignTimeModel>().Model.FindEntityType(clr)!;var table=entity.GetTableName()!;
                foreach(var p in entity.GetProperties())
                {
                    if(!columns.TryGetValue((table,p.GetColumnName()),out var actual))throw new InvalidOperationException("Ledger column missing.");
                    var store=(p.GetColumnType()??p.GetRelationalTypeMapping().StoreType).ToLowerInvariant();
                    var type=store.Split('(')[0];var normalized=actual.Type=="timestamp"?"rowversion":actual.Type;
                    if(type!=normalized||actual.Nullable!=p.IsNullable||actual.Identity)throw new InvalidOperationException("Ledger type/nullability/identity differs from model.");
                    var length=Regex.Match(store,@"\((max|\d+)\)").Groups[1].Value;
                    if(type is "nvarchar" or "varchar" or "char" && length!=""&&actual.Length!=(length=="max"?-1:int.Parse(length)*(type=="nvarchar"?2:1)))
                        throw new InvalidOperationException("Ledger string length differs from model.");
                }
                foreach(var key in entity.GetKeys())
                    if(!indexes.TryGetValue((table,key.GetName()!),out var actual)||!actual.Unique||!actual.Columns.Values.SequenceEqual(key.Properties.Select(p=>p.GetColumnName())))throw new InvalidOperationException("Ledger primary/alternate key mismatch.");
                foreach(var index in entity.GetIndexes())
                    if(!indexes.TryGetValue((table,index.GetDatabaseName()!),out var actual)||actual.Unique!=index.IsUnique||!actual.Columns.Values.SequenceEqual(index.Properties.Select(p=>p.GetColumnName())))throw new InvalidOperationException("Ledger index mismatch.");
                foreach(var check in entity.GetCheckConstraints())if(!checks.Contains((table,check.Name!)))throw new InvalidOperationException("Ledger CHECK missing.");
                foreach(var fk in entity.GetForeignKeys())if(!foreignKeys.Contains((table,fk.GetConstraintName()!)))throw new InvalidOperationException("Ledger FK missing.");
            }
            return true;
        }
        finally{if(opened)await db.Database.CloseConnectionAsync();}
    }
    public static async Task<bool> IsLedgerAsync(KDContext db,int orderId)=>await AvailableAsync(db)&&await db.OrderPayments.AnyAsync(p=>p.IdOrder==orderId);
    public static async Task RequireLegacyAsync(KDContext db,int orderId)
    {if(await IsLedgerAsync(db,orderId))throw new OrderValueException("Đơn sử dụng Payment Ledger; không được ghi thanh toán bằng luồng legacy/demo.");}
    public static async Task<bool> HasObligationAsync(KDContext db,int orderId)=>await AvailableAsync(db)&&await db.OrderPayments.AnyAsync(p=>p.IdOrder==orderId&&p.Status!=LedgerStatus.Failed&&p.Status!=LedgerStatus.Cancelled);
}
