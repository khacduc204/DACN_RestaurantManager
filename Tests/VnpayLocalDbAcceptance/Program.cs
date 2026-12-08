using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

const string name="KD_VnpayPhase2_Test_6a1bf55ec5ec4c9c981cc89ccf7e72b1";
const string server=@"(localdb)\MSSQLLocalDB";
const string expectedHash="4EAF39A754290CE7E7DC414A1353909326BC7BD5B0888ABFBD7CF6A14AA9300C";
const string proposal="docs/sql/KD_Restaurant_VnpayPhase2_NewFixture_Revision.sql";
const string manifest="docs/runtime/VnpayPhase2AcceptanceFixture.json";
if(args.Length!=1||args[0] is not("--setup" or "--checks" or "--checks-remaining" or "--checks-extra" or "--inspect" or "--complete-owned-setup" or "--complete-promotion-base"))throw new Exception("Explicit acceptance mode required");
var bytes=await File.ReadAllBytesAsync(proposal);var hash=Convert.ToHexString(SHA256.HashData(bytes));
if(hash!=expectedHash)throw new Exception("Proposal SHA256 mismatch; STOP");
var cs=new SqlConnectionStringBuilder{DataSource=server,InitialCatalog=name,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false,MultipleActiveResultSets=false};
var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString,o=>o.CommandTimeout(20)).Options;
async Task<SqlConnection> Open(string catalog)
{
    if(catalog!=name&&catalog!="master")throw new Exception("Target rejected");
    var target=new SqlConnectionStringBuilder(cs.ConnectionString){InitialCatalog=catalog};
    if(target.DataSource!=server||target.InitialCatalog!=catalog)throw new Exception("Wrong target");
    var c=new SqlConnection(target.ConnectionString);await c.OpenAsync();
    await using var cmd=c.CreateCommand();cmd.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName'))";
    await using var r=await cmd.ExecuteReaderAsync();await r.ReadAsync();
    if(r.GetString(0)!=catalog||!r.GetString(1).StartsWith("LOCALDB#",StringComparison.OrdinalIgnoreCase))throw new Exception("Wrong server/database");return c;
}
if(args[0]=="--inspect")
{
    await using var c=await Open(name);await using var cmd=c.CreateCommand();
    cmd.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),@@TRANCOUNT,XACT_STATE(),OBJECT_ID(N'dbo.tblVnpayPayment',N'U'),OBJECT_ID(N'dbo.tblVnpayIpnEvent',N'U'); SELECT name FROM sys.tables ORDER BY name;";
    await using var r=await cmd.ExecuteReaderAsync();await r.ReadAsync();
    Console.WriteLine($"READ-ONLY: Database={r.GetString(0)} Instance={r.GetString(1)} State={r.GetString(2)} TranCount={Convert.ToInt32(r.GetValue(3))} XactState={Convert.ToInt32(r.GetValue(4))} ProviderExists={!r.IsDBNull(5)} EventsExist={!r.IsDBNull(6)}");
    await r.NextResultAsync();while(await r.ReadAsync())Console.WriteLine("BASE TABLE: "+r.GetString(0));
    await r.DisposeAsync();
    cmd.CommandText="SELECT (SELECT COUNT(*) FROM sys.key_constraints WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayPayment'),OBJECT_ID(N'dbo.tblVnpayIpnEvent')) AND type='PK') AS PKCount,(SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayPayment'),OBJECT_ID(N'dbo.tblVnpayIpnEvent'))) AS FKCount,(SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayPayment'),OBJECT_ID(N'dbo.tblVnpayIpnEvent'))) AS CheckCount,(SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID(N'dbo.tblVnpayPayment'),OBJECT_ID(N'dbo.tblVnpayIpnEvent')) AND index_id>0 AND is_primary_key=0) AS SecondaryIndexCount,(SELECT COUNT(*) FROM sys.tables WHERE name LIKE N'VnpayRollbackProbe_%') AS RollbackProbes;";
    await using var final=await cmd.ExecuteReaderAsync();await final.ReadAsync();
    Console.WriteLine($"FINAL METADATA: PK={final.GetInt32(0)} FK={final.GetInt32(1)} CHECK={final.GetInt32(2)} SECONDARY_INDEX={final.GetInt32(3)} ROLLBACK_PROBE_TABLES={final.GetInt32(4)}");return;
}
if(args[0] is "--setup" or "--complete-owned-setup")
{
    if(args[0]=="--complete-owned-setup")
    {
        // Recovery ONLY for the database this very task created from the verified absent state.
        // Never reuse or overwrite an unknown/pre-existing database, or delete any object.
        var journal=await File.ReadAllTextAsync("docs/PaymentLedgerPhase2LocalDbSetup.log");
        if(!journal.Contains("PREFLIGHT PASS: exact LocalDB; proposed database absent; hash "+hash)||!journal.Contains("BASE TABLES:"))throw new Exception("No evidence of task-owned creation; STOP");
        await using var own=await Open(name);await using var check=own.CreateCommand();
        check.CommandText="SELECT CASE WHEN OBJECT_ID(N'dbo.tblVnpayPayment',N'U') IS NULL AND OBJECT_ID(N'dbo.tblVnpayIpnEvent',N'U') IS NULL AND OBJECT_ID(N'dbo.tblOrderPayment',N'U') IS NULL AND OBJECT_ID(N'dbo.tblOrderPaymentAdjustment',N'U') IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.tblUser) AND NOT EXISTS(SELECT 1 FROM dbo.tblOrder) THEN 1 ELSE 0 END";
        if(Convert.ToInt32(await check.ExecuteScalarAsync())!=1)throw new Exception("Owned incomplete setup state not proven; STOP");
        Console.WriteLine("OWNED SETUP RECOVERY: no provider objects, no user/order data, two missing ledger prerequisites; no delete/overwrite");
    }
    else
    {
    await using(var master=await Open("master"))
    {
        await using var cmd=master.CreateCommand();cmd.CommandText="SELECT COUNT(*) FROM sys.databases WHERE name=@name";cmd.Parameters.AddWithValue("@name",name);
        if(Convert.ToInt32(await cmd.ExecuteScalarAsync())!=0)throw new Exception("Database already exists; STOP without overwrite/delete");
        Console.WriteLine("PREFLIGHT PASS: exact LocalDB; proposed database absent; hash "+hash);
        cmd.Parameters.Clear();cmd.CommandText=$"CREATE DATABASE [{name}]";await cmd.ExecuteNonQueryAsync();
    }
    }
    await using(var db=new LedgerFixture(options))
    {
        // Dependency closure only: source model schema needed for payment/points/promo and
        // evidence readers. Provider tables are EXCLUDED and created only by approved file.
        var batches=Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$");
        string? Table(string batch)=>Regex.Match(batch,@"CREATE TABLE (?:\[dbo\]\.)?\[([^]]+)\]").Groups[1] is {Success:true} g?g.Value:null;
        var tables=batches.Select(b=>(Name:Table(b),Sql:b)).Where(x=>x.Name!=null).ToDictionary(x=>x.Name!,x=>x.Sql);
        var required=new HashSet<string>{"tblUser","tblRolePermission","tblUserBranch","tblOrder","tblOrder_detail","tblMomoPayment","tblPaymentTender","tblPaymentMethodAdjustment","tblPromotionUsage","tblPointHistory","tblOrder_cancelled","BookingCancellation","tblOrderPayment","tblOrderPaymentAdjustment"};
        bool changed;
        do{changed=false;foreach(var t in required.ToArray())
        {if(!tables.TryGetValue(t,out var sql))throw new Exception("Missing base model table "+t);foreach(Match m in Regex.Matches(sql,@"REFERENCES (?:\[dbo\]\.)?\[([^]]+)\]"))changed|=required.Add(m.Groups[1].Value);}}while(changed);
        if(required.Any(t=>t.StartsWith("tblVnpay")))throw new Exception("Provider table must come from approved proposal only");
        if(args[0]=="--complete-owned-setup")required=new(){"tblOrderPayment","tblOrderPaymentAdjustment"};
        foreach(var batch in batches)
        {
            var table=Table(batch);
            var index=Regex.Match(batch,@"CREATE (?:UNIQUE )?INDEX .* ON (?:\[dbo\]\.)?\[([^]]+)\]");
            if(table!=null&&required.Contains(table)||index.Success&&required.Contains(index.Groups[1].Value))await db.Database.ExecuteSqlRawAsync(batch);
        }
        Console.WriteLine("BASE TABLES: "+string.Join(",",required.Order()));
    }
    // Execute exact original bytes decoded as UTF8, no replacement/batch splitting/wrapping.
    await using(var c=await Open(name))
    {
        await using var pre=c.CreateCommand();pre.CommandText="SELECT @@TRANCOUNT";
        if(Convert.ToInt32(await pre.ExecuteScalarAsync())!=0)throw new Exception("Open transaction");
        await using var cmd=c.CreateCommand();cmd.CommandTimeout=30;cmd.CommandText=Encoding.UTF8.GetString(bytes);
        try{await cmd.ExecuteNonQueryAsync();Console.WriteLine("APPROVED PROPOSAL COMMITTED");}
        catch(Exception ex)
        {
            Console.WriteLine("ORIGINAL SQL ERROR: "+ex);
            pre.CommandText="SELECT @@TRANCOUNT,XACT_STATE(),OBJECT_ID(N'dbo.tblVnpayPayment',N'U'),OBJECT_ID(N'dbo.tblVnpayIpnEvent',N'U')";
            await using var r=await pre.ExecuteReaderAsync();await r.ReadAsync();Console.WriteLine($"DDL FAILURE: {ex.Message}; TranCount={Convert.ToInt32(r.GetValue(0))} XactState={Convert.ToInt32(r.GetValue(1))} ProviderExists={!r.IsDBNull(2)} EventsExist={!r.IsDBNull(3)}");throw;
        }
    }
    Directory.CreateDirectory("docs/runtime");await File.WriteAllTextAsync(manifest,JsonSerializer.Serialize(new{Database=name,Server=server,Hash=hash,CreatedUtc=DateTime.UtcNow}));
    Console.WriteLine("SETUP COMPLETE; no fixture deleted; no other database accessed.");return;
}
if(!File.Exists(manifest))throw new Exception("No successful setup manifest; STOP");
using(var doc=JsonDocument.Parse(await File.ReadAllTextAsync(manifest)))
    if(doc.RootElement.GetProperty("Database").GetString()!=name||doc.RootElement.GetProperty("Hash").GetString()!=hash)throw new Exception("Fixture manifest mismatch");
await using(var c=await Open(name)){}
if(args[0]=="--complete-promotion-base")
{
    await using var db=new LedgerFixture(options);
    var batches=Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$");
    foreach(var table in new[]{"tblOrderPromotion","tblPromotionBranch"})
    {
        await using(var c=await Open(name))
        {
            await using var cmd=c.CreateCommand();cmd.CommandText="SELECT OBJECT_ID(@object,N'U')";cmd.Parameters.AddWithValue("@object","dbo."+table);
            if(await cmd.ExecuteScalarAsync() is not DBNull)throw new Exception("Base table already exists; no overwrite: "+table);
        }
        foreach(var batch in batches.Where(b=>Regex.IsMatch(b,@"CREATE TABLE (?:\[dbo\]\.)?\["+table+@"\]")||Regex.IsMatch(b,@"CREATE (?:UNIQUE )?INDEX .* ON (?:\[dbo\]\.)?\["+table+@"\]")))await db.Database.ExecuteSqlRawAsync(batch);
        Console.WriteLine("ADDED MISSING BASE DEPENDENCY ONLY: "+table);
    }
    return;
}
await SqlChecks.RunAsync(options,cs.ConnectionString,args[0] is "--checks-remaining" or "--checks-extra",args[0]=="--checks-extra");
