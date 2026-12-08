using System.Data;
using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KD_Restaurant.Services;

// Read bounded catalog rows, then join their IDs in managed code. The former SQL join
// expanded several catalog views into a large compilation plan for only 4-5 FK columns.
internal static class PaymentForeignKeyMetadata
{
    internal static async Task<Dictionary<(string,string),(string Schema,string Table,SortedDictionary<int,string> Columns)>> ReadAsync(
        KDContext db,string first,string second)
    {
        await using var cmd=db.Database.GetDbConnection().CreateCommand();
        cmd.CommandTimeout=10;cmd.Transaction=db.Database.CurrentTransaction?.GetDbTransaction();
        void Parameter(string name,object value,DbType type)
        {var p=cmd.CreateParameter();p.ParameterName=name;p.Value=value;p.DbType=type;cmd.Parameters.Add(p);}
        Parameter("@first","dbo."+first,DbType.String);Parameter("@second","dbo."+second,DbType.String);
        cmd.CommandText="""
DECLARE @a int=OBJECT_ID(@first,N'U'),@b int=OBJECT_ID(@second,N'U');
SELECT object_id,parent_object_id,referenced_object_id,name,is_disabled,is_not_trusted,delete_referential_action
FROM sys.foreign_keys WHERE parent_object_id IN(@a,@b) OPTION(MAXDOP 1);
SELECT constraint_object_id,parent_column_id,referenced_column_id,constraint_column_id
FROM sys.foreign_key_columns WHERE parent_object_id IN(@a,@b) OPTION(MAXDOP 1);
""";
        var definitions=new Dictionary<int,(int Parent,int Reference,string Name)>();
        var columns=new List<(int ForeignKey,int ParentColumn,int ReferenceColumn,int Ordinal)>();
        await using(var r=await cmd.ExecuteReaderAsync())
        {
            while(await r.ReadAsync())
            {
                if(r.GetBoolean(4)||r.GetBoolean(5)||Convert.ToInt32(r.GetValue(6))!=0)
                    throw new InvalidOperationException("Payment FK must be enabled, trusted NO ACTION.");
                definitions.Add(r.GetInt32(0),(r.GetInt32(1),r.GetInt32(2),r.GetString(3)));
            }
            await r.NextResultAsync();
            while(await r.ReadAsync())columns.Add((r.GetInt32(0),r.GetInt32(1),r.GetInt32(2),r.GetInt32(3)));
        }
        var result=new Dictionary<(string,string),(string Schema,string Table,SortedDictionary<int,string> Columns)>();
        if(definitions.Count==0)return result; // Caller still requires every FK from the EF model.
        var ids=definitions.Values.SelectMany(f=>new[]{f.Parent,f.Reference}).Distinct().OrderBy(id=>id).ToArray();
        cmd.Parameters.Clear();
        for(var i=0;i<ids.Length;i++)Parameter("@id"+i,ids[i],DbType.Int32);
        var list=string.Join(",",Enumerable.Range(0,ids.Length).Select(i=>"@id"+i));
        cmd.CommandText=$"SELECT object_id,name,schema_id FROM sys.tables WHERE object_id IN({list}) OPTION(MAXDOP 1);"+
            "SELECT schema_id,name FROM sys.schemas;"+
            $"SELECT object_id,column_id,name FROM sys.columns WHERE object_id IN({list}) OPTION(MAXDOP 1);";
        var tables=new Dictionary<int,(string Name,int Schema)>();
        var schemas=new Dictionary<int,string>();
        var names=new Dictionary<(int,int),string>();
        await using(var r=await cmd.ExecuteReaderAsync())
        {
            while(await r.ReadAsync())tables.Add(r.GetInt32(0),(r.GetString(1),r.GetInt32(2)));
            await r.NextResultAsync();while(await r.ReadAsync())schemas.Add(r.GetInt32(0),r.GetString(1));
            await r.NextResultAsync();while(await r.ReadAsync())names.Add((r.GetInt32(0),r.GetInt32(1)),r.GetString(2));
        }
        foreach(var (id,fk) in definitions)
        {
            if(!tables.TryGetValue(fk.Parent,out var parent)||!tables.TryGetValue(fk.Reference,out var reference)||
                !schemas.TryGetValue(reference.Schema,out var schema))throw new InvalidOperationException("Payment FK object metadata incomplete.");
            var shape=new SortedDictionary<int,string>();
            foreach(var column in columns.Where(c=>c.ForeignKey==id))
            {
                if(!names.TryGetValue((fk.Parent,column.ParentColumn),out var before)||
                    !names.TryGetValue((fk.Reference,column.ReferenceColumn),out var after))
                    throw new InvalidOperationException("Payment FK column metadata incomplete.");
                shape.Add(column.Ordinal,before+":"+after);
            }
            if(shape.Count==0)throw new InvalidOperationException("Payment FK columns missing.");
            result.Add((parent.Name,fk.Name),(schema,reference.Name,shape));
        }
        return result;
    }
}
