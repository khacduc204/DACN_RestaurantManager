using KD_Restaurant.Models;
using KD_Restaurant.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

internal static class LedgerSchemaChecks
{
    public static async Task<int> RunAsync()
    {
        var name="KD_LedgerPhase1_Test_"+Guid.NewGuid().ToString("N");
        var target=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=name,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
        if(target.DataSource!=@"(localdb)\MSSQLLocalDB"||!Regex.IsMatch(name,@"^KD_LedgerPhase1_Test_[a-f0-9]{32}$"))throw new Exception("Schema fixture target rejected");
        var master=new SqlConnectionStringBuilder(target.ConnectionString){InitialCatalog="master"};
        await using(var c=new SqlConnection(master.ConnectionString))
        {
            await c.OpenAsync();await using var cmd=c.CreateCommand();cmd.CommandText=$"CREATE DATABASE [{name}]";await cmd.ExecuteNonQueryAsync();
        }
        var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(target.ConnectionString).Options;
        await using(var db=new LedgerFixture(options))
            if(await PaymentLedgerStore.AvailableAsync(db))throw new Exception("Absent ledger schema must remain legacy");
        Console.WriteLine("PASS: absent schema detected without querying ledger rows");
        // Deliberately malformed fixtures only; retained for inspection, never production DDL.
        await using(var db=new LedgerFixture(options))
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE dbo.tblOrderPayment (Id int NOT NULL PRIMARY KEY)");
        await MustReject(options,"partial schema cannot enable legacy fallback");
        await using(var db=new LedgerFixture(options))
            await db.Database.ExecuteSqlRawAsync("CREATE TABLE dbo.tblOrderPaymentAdjustment (Id int NOT NULL PRIMARY KEY)");
        await MustReject(options,"wrong ledger column/key schema rejected");
        Console.WriteLine("Schema fixture retained: "+name);
        return 3;
    }
    private static async Task MustReject(DbContextOptions<KDContext> options,string label)
    {
        await using var db=new LedgerFixture(options);
        try{await PaymentLedgerStore.AvailableAsync(db);}
        catch(InvalidOperationException){Console.WriteLine("PASS: "+label);return;}
        throw new Exception(label);
    }
}
