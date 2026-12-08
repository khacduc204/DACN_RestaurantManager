using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static partial class SqlRefundAcceptance
{
    private const string Database="KD_VnpaySandbox_P32_Test_45d6f72f971446c6a2f52f34e9d59308";
    private const string ExpectedHash="95C43D15D53623280DBD6DABDEB71D784B38188693C2945F772E9EE521AF0FC3";
    private static readonly string Connection=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=Database,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false,MultipleActiveResultSets=false}.ConnectionString;
    private static readonly DbContextOptions<KDContext> DbOptions=new DbContextOptionsBuilder<KDContext>().UseSqlServer(Connection).Options;
    private static async Task<SqlConnection> OpenAsync()
    {
        var c=new SqlConnection(Connection);await c.OpenAsync();
        try
        {
            await using var cmd=c.CreateCommand();cmd.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),@@TRANCOUNT";
            await using var r=await cmd.ExecuteReaderAsync();await r.ReadAsync();
            if(r.GetString(0)!=Database||!r.GetString(1).StartsWith("LOCALDB#",StringComparison.OrdinalIgnoreCase)||r.GetString(2)!="ONLINE"||r.GetInt32(3)!=0)throw new Exception("Wrong target/state; STOP");
            Console.WriteLine("IDENTITY PASS: "+Database+" / "+r.GetString(1)+" / ONLINE / no transaction");return c;
        }
        catch{await c.DisposeAsync();throw;}
    }
    public static async Task DeployAsync()
    {
        var path="docs/sql/KD_Restaurant_VnpayRefund_LocalDb_Proposal.sql";var bytes=await File.ReadAllBytesAsync(path);
        if(Convert.ToHexString(SHA256.HashData(bytes))!=ExpectedHash)throw new Exception("Proposal SHA256 mismatch; STOP");
        var script=new UTF8Encoding(false,true).GetString(bytes);
        if(System.Text.RegularExpressions.Regex.IsMatch(script,@"(?im)^\s*GO\s*$"))throw new Exception("Unexpected batch separators; STOP");
        await using var c=await OpenAsync();
        var before=await CatalogAsync(c);
        if(before.Tables.Contains("dbo.tblVnpayRefund")||before.Tables.Contains("dbo.tblVnpayRefundAudit"))throw new Exception("Refund table already exists; STOP");
        await using(var pre=c.CreateCommand())
        {
            pre.CommandText="SELECT COUNT(*) FROM dbo.tblUser WHERE IdUser=20 AND UserName=N'p32-synthetic-customer' AND IsActive=1; SELECT COUNT(*) FROM dbo.tblOrder WHERE IdOrder IN(1,2);";
            await using var r=await pre.ExecuteReaderAsync();await r.ReadAsync();if(r.GetInt32(0)!=1)throw new Exception("Missing P32 marker; STOP");await r.NextResultAsync();await r.ReadAsync();if(r.GetInt32(0)!=2)throw new Exception("Missing fixture baseline; STOP");
        }
        // Execute exactly the reviewed bytes in one command/connection; no auto retry or outer transaction.
        try{await using var cmd=c.CreateCommand();cmd.CommandTimeout=60;cmd.CommandText=script;await cmd.ExecuteNonQueryAsync();}
        catch(Exception e)
        {
            await using var state=c.CreateCommand();state.CommandText="SELECT @@TRANCOUNT,XACT_STATE(),OBJECT_ID(N'dbo.tblVnpayRefund',N'U'),OBJECT_ID(N'dbo.tblVnpayRefundAudit',N'U')";
            await using var r=await state.ExecuteReaderAsync();await r.ReadAsync();
            Console.WriteLine($"DDL FAILED: {e.GetType().Name}; transactionCount={r.GetInt32(0)} state={r.GetInt32(1)} tablesAbsent={r.IsDBNull(2)&&r.IsDBNull(3)}; no retry");throw;
        }
        var after=await CatalogAsync(c);
        if(after.Tables.Except(before.Tables).Order().SequenceEqual(new[]{"dbo.tblVnpayRefund","dbo.tblVnpayRefundAudit"}.Order())!=true||before.Tables.Except(after.Tables).Any())throw new Exception("Unexpected table delta; STOP");
        if(before.Schema!=after.Schema||before.History!=after.History||before.Rows!=after.Rows)throw new Exception("Existing schema/history/count fingerprint changed; STOP");
        await using var db=new KDContext(DbOptions);await VnpayRefundStore.RequireAsync(db);
        if(await db.VnpayRefunds.AnyAsync()||await db.VnpayRefundAudits.AnyAsync())throw new Exception("Unexpected refund data after DDL");
        Console.WriteLine("DDL COMMITTED: exact SHA256="+ExpectedHash+"; only 2 tables added; 2 PK/4 FK/4 CHECK/8 indexes verified by model inspector; tables empty; existing table counts/schema/history unchanged.");
        await InspectHostAsync(c);
    }
    private sealed record Catalog(string[] Tables,string Schema,string History,string Rows);
    private static async Task<Catalog> CatalogAsync(SqlConnection c)
    {
        async Task<string> Scalar(string sql){await using var cmd=c.CreateCommand();cmd.CommandText=sql;return Convert.ToString(await cmd.ExecuteScalarAsync())??"";}
        var tables=new List<string>();await using(var cmd=c.CreateCommand())
        {cmd.CommandText="SELECT SCHEMA_NAME(schema_id)+'.'+name FROM sys.tables ORDER BY schema_id,name";await using var r=await cmd.ExecuteReaderAsync();while(await r.ReadAsync())tables.Add(r.GetString(0));}
        // Exclude exactly the two new objects; preserve definitions of all older columns/keys/indexes.
        var schema=await Scalar("""
SELECT (SELECT s.name AS [schema],t.name AS [table],c.name AS [column],TYPE_NAME(c.system_type_id) AS [type],c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,dc.definition
 FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id JOIN sys.columns c ON c.object_id=t.object_id
 LEFT JOIN sys.default_constraints dc ON dc.object_id=c.default_object_id WHERE t.name NOT IN(N'tblVnpayRefund',N'tblVnpayRefundAudit') ORDER BY s.name,t.name,c.column_id FOR JSON PATH) AS columns_json,
 (SELECT OBJECT_SCHEMA_NAME(i.object_id) AS [schema],OBJECT_NAME(i.object_id) AS [table],i.name,i.is_unique,i.is_primary_key,i.filter_definition,ic.key_ordinal,ic.is_descending_key,c.name AS [column]
 FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
 WHERE OBJECTPROPERTY(i.object_id,'IsUserTable')=1 AND OBJECT_NAME(i.object_id) NOT IN(N'tblVnpayRefund',N'tblVnpayRefundAudit') ORDER BY i.object_id,i.index_id,ic.index_column_id FOR JSON PATH) AS indexes_json,
 (SELECT OBJECT_NAME(parent_object_id) AS [table],name,definition,is_disabled,is_not_trusted FROM sys.check_constraints WHERE OBJECT_NAME(parent_object_id) NOT IN(N'tblVnpayRefund',N'tblVnpayRefundAudit') ORDER BY parent_object_id,name FOR JSON PATH) AS checks_json,
 (SELECT OBJECT_NAME(f.parent_object_id) AS [table],f.name,OBJECT_SCHEMA_NAME(f.referenced_object_id) AS principal_schema,OBJECT_NAME(f.referenced_object_id) AS principal_table,f.delete_referential_action,f.update_referential_action,f.is_disabled,f.is_not_trusted,k.constraint_column_id,k.parent_column_id,k.referenced_column_id
 FROM sys.foreign_keys f JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id WHERE OBJECT_NAME(f.parent_object_id) NOT IN(N'tblVnpayRefund',N'tblVnpayRefundAudit') ORDER BY f.parent_object_id,f.name,k.constraint_column_id FOR JSON PATH) AS fk_json FOR JSON PATH,WITHOUT_ARRAY_WRAPPER
""");
        var counts=await Scalar("SELECT OBJECT_SCHEMA_NAME(object_id) AS [schema],OBJECT_NAME(object_id) AS [table],SUM(rows) AS rows FROM sys.partitions WHERE index_id IN(0,1) AND OBJECTPROPERTY(object_id,'IsUserTable')=1 AND OBJECT_NAME(object_id) NOT IN(N'tblVnpayRefund',N'tblVnpayRefundAudit') GROUP BY object_id ORDER BY object_id FOR JSON PATH");
        var history=tables.Contains("dbo.__EFMigrationsHistory")?await Scalar("SELECT MigrationId,ProductVersion FROM dbo.__EFMigrationsHistory ORDER BY MigrationId FOR JSON PATH"):"ABSENT";
        string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
        return new(tables.ToArray(),Hash(schema),Hash(history),Hash(counts));
    }
    private static async Task InspectHostAsync(SqlConnection c)
    {
        await using var cmd=c.CreateCommand();cmd.CommandText="SELECT COUNT(*) FROM dbo.tblUser u JOIN dbo.tblRole r ON r.IdRole=u.IdRole WHERE u.IdUser=90020 AND u.UserName=N'p32-refund-admin' AND u.IsActive=1 AND r.RoleName=N'Admin'";
        var account=Convert.ToInt32(await cmd.ExecuteScalarAsync())==1;
        cmd.CommandText="SELECT u.IdUser,u.UserName,r.RoleName FROM dbo.tblUser u JOIN dbo.tblRole r ON r.IdRole=u.IdRole WHERE u.IsActive=1 AND r.RoleName IN(N'Admin',N'Manager',N'Staff')";
        await using(var reader=await cmd.ExecuteReaderAsync())while(await reader.ReadAsync())Console.WriteLine($"EXISTING FIXTURE EMPLOYEE: {reader.GetInt32(0)} / {reader.GetString(1)} / {reader.GetString(2)}");
        var keys=new[]{"Vnpay__Sandbox__TmnCode","Vnpay__Sandbox__HashSecret","Vnpay__QueryDrServerIp","SandboxP32__LoginToken"};
        Console.WriteLine("HOST CHECK: "+JsonSerializer.Serialize(new{SyntheticAdminMarkerPresent=account,ConfigurationPresence=keys.ToDictionary(k=>k,k=>!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k,EnvironmentVariableTarget.Process))),HostStarted=false,ProviderCalled=false}));
    }
}
