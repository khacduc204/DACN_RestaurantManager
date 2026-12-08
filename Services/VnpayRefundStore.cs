using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using System.Text.RegularExpressions;

namespace KD_Restaurant.Services;

public static class VnpayRefundStore
{
    public static Task<bool> AvailableAsync(KDContext db)=>PaymentSchemaVerificationCache.VerifyAsync(db,nameof(VnpayRefundStore),InspectAsync);
    private static async Task<bool> InspectAsync(KDContext db)
    {
        if(!db.Database.IsRelational())return true;
        if(!db.Database.IsSqlServer())throw new InvalidOperationException("VNPAY requires reviewed SQL Server schema.");
        var connection=db.Database.GetDbConnection();var opened=connection.State!=System.Data.ConnectionState.Open;
        if(opened)await db.Database.OpenConnectionAsync();
        try
        {
            await using var cmd=connection.CreateCommand();cmd.CommandTimeout=10;cmd.Transaction=db.Database.CurrentTransaction?.GetDbTransaction();
            cmd.CommandText="SELECT HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'VIEW DEFINITION'); SELECT COUNT(*) FROM sys.tables WHERE schema_id=SCHEMA_ID(N'dbo') AND name IN(N'tblVnpayRefund',N'tblVnpayRefundAudit');";
            int count;
            await using(var r=await cmd.ExecuteReaderAsync())
            {
                await r.ReadAsync();if(r.IsDBNull(0)||Convert.ToInt32(r.GetValue(0))!=1)throw new InvalidOperationException("Cannot verify VNPAY metadata.");
                await r.NextResultAsync();await r.ReadAsync();count=r.GetInt32(0);
            }
            if(count==0)return false;if(count!=2)throw new InvalidOperationException("Partial VNPAY schema.");
            cmd.CommandText="""
DECLARE @first int=OBJECT_ID(N'dbo.tblVnpayRefund',N'U'), @second int=OBJECT_ID(N'dbo.tblVnpayRefundAudit',N'U');
SELECT CASE WHEN c.object_id=@first THEN N'tblVnpayRefund' ELSE N'tblVnpayRefundAudit' END,c.name,TYPE_NAME(c.system_type_id),c.is_nullable,c.max_length,c.is_identity
FROM sys.columns c
WHERE c.object_id IN(@first,@second) OPTION(MAXDOP 1);
SELECT CASE WHEN i.object_id=@first THEN N'tblVnpayRefund' ELSE N'tblVnpayRefundAudit' END,i.name,i.is_unique,c.name,ic.key_ordinal,i.is_disabled,i.filter_definition
FROM sys.indexes i
JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
JOIN sys.columns c ON c.object_id=i.object_id AND c.column_id=ic.column_id
WHERE i.object_id IN(@first,@second) AND ic.key_ordinal>0 OPTION(MAXDOP 1);
SELECT CASE WHEN cc.parent_object_id=@first THEN N'tblVnpayRefund' ELSE N'tblVnpayRefundAudit' END,cc.name,cc.is_disabled,cc.is_not_trusted
FROM sys.check_constraints cc
WHERE cc.parent_object_id IN(@first,@second) OPTION(MAXDOP 1);
""";
            var columns=new Dictionary<(string,string),(string Type,bool Nullable,int Length,bool Identity)>();
            var indexes=new Dictionary<(string,string),(bool Unique,string? Filter,SortedDictionary<int,string> Columns)>();
            var checks=new HashSet<(string,string)>();
            var fks=new Dictionary<(string,string),(string Schema,string Table,SortedDictionary<int,string> Columns)>();
            await using(var r=await cmd.ExecuteReaderAsync())
            {
                while(await r.ReadAsync())columns[(r.GetString(0),r.GetString(1))]=(r.GetString(2),r.GetBoolean(3),r.GetInt16(4),r.GetBoolean(5));
                await r.NextResultAsync();while(await r.ReadAsync())
                {
                    if(r.GetBoolean(5))throw new InvalidOperationException("VNPAY index disabled.");
                    var key=(r.GetString(0),r.GetString(1));if(!indexes.TryGetValue(key,out var index))indexes[key]=index=(r.GetBoolean(2),r.IsDBNull(6)?null:r.GetString(6),new());
                    index.Columns[Convert.ToInt32(r.GetValue(4))]=r.GetString(3);
                }
                await r.NextResultAsync();while(await r.ReadAsync())
                {if(r.GetBoolean(2)||r.GetBoolean(3))throw new InvalidOperationException("Untrusted VNPAY CHECK.");checks.Add((r.GetString(0),r.GetString(1)));}
            }
            fks=await PaymentForeignKeyMetadata.ReadAsync(db,"tblVnpayRefund","tblVnpayRefundAudit");
            static string Normalize(string? value)=>Regex.Replace(value??"",@"[\s\[\]()]","").ToUpperInvariant();
            foreach(var clr in new[]{typeof(VnpayRefund),typeof(VnpayRefundAudit)})
            {
                var entity=db.GetService<IDesignTimeModel>().Model.FindEntityType(clr)!;var table=entity.GetTableName()!;
                foreach(var property in entity.GetProperties())
                {
                    var store=property.GetColumnType()??property.GetRelationalTypeMapping().StoreType;
                    if(!columns.TryGetValue((table,property.GetColumnName()),out var actual)||actual.Nullable!=property.IsNullable||actual.Identity||
                        store.Split('(')[0]!=(actual.Type=="timestamp"?"rowversion":actual.Type))throw new InvalidOperationException("VNPAY column type/nullability mismatch.");
                    var length=Regex.Match(store,@"\((\d+)\)").Groups[1].Value;
                    if((store.StartsWith("nvarchar")||store.StartsWith("char"))&&length!=""&&actual.Length!=int.Parse(length)*(store.StartsWith("nvarchar")?2:1))throw new InvalidOperationException("VNPAY length mismatch.");
                }
                foreach(var key in entity.GetKeys())if(!indexes.TryGetValue((table,key.GetName()!),out var i)||!i.Unique||!i.Columns.Values.SequenceEqual(key.Properties.Select(p=>p.GetColumnName())))throw new InvalidOperationException("VNPAY key mismatch.");
                foreach(var index in entity.GetIndexes())if(!indexes.TryGetValue((table,index.GetDatabaseName()!),out var i)||i.Unique!=index.IsUnique||Normalize(i.Filter)!=Normalize(index.GetFilter())||!i.Columns.Values.SequenceEqual(index.Properties.Select(p=>p.GetColumnName())))throw new InvalidOperationException("VNPAY index mismatch.");
                foreach(var check in entity.GetCheckConstraints())if(!checks.Contains((table,check.Name!)))throw new InvalidOperationException("VNPAY CHECK missing.");
                foreach(var fk in entity.GetForeignKeys())
                    if(!fks.TryGetValue((table,fk.GetConstraintName()!),out var actual)||actual.Schema!=(fk.PrincipalEntityType.GetSchema()??"dbo")||actual.Table!=fk.PrincipalEntityType.GetTableName()||
                        !actual.Columns.Values.SequenceEqual(fk.Properties.Zip(fk.PrincipalKey.Properties,(p,k)=>p.GetColumnName()+":"+k.GetColumnName())))throw new InvalidOperationException("VNPAY FK mapping mismatch.");
            }
            return true;
        }
        finally{if(opened)await db.Database.CloseConnectionAsync();}
    }
    public static async Task RequireAsync(KDContext db)
    {if(!await PaymentLedgerStore.AvailableAsync(db)||!await AvailableAsync(db))throw new InvalidOperationException("Schema refund chưa được phê duyệt/triển khai; không gửi API.");}
}
public sealed record VnpayRefundBalance(long Captured,long Held,long Refunded,long Available)
{
    public static VnpayRefundBalance Calculate(int captured,IEnumerable<VnpayRefund> requests)
    {
        var rows=requests.ToArray();if(captured<=0||rows.Any(r=>r.Amount<=0||!Enum.IsDefined(r.State)))throw new InvalidOperationException("Invalid refund balance.");
        var held=rows.Where(r=>r.State is VnpayRefundState.Pending or VnpayRefundState.Unknown).Sum(r=>(long)r.Amount);
        var done=rows.Where(r=>r.State==VnpayRefundState.Succeeded).Sum(r=>(long)r.Amount);
        if(held+done>captured)throw new InvalidOperationException("Refund exceeds receipt; stop.");
        return new(captured,held,done,captured-held-done);
    }
}
