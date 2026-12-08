using KD_Restaurant.Models;
using KD_Restaurant.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

internal static class FinalDdlFixture
{
    public static async Task RunAsync()
    {
        var database="KD_Demo_Isolated_Ddl_"+Guid.NewGuid().ToString("N");
        var builder=new SqlConnectionStringBuilder {DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
        Console.WriteLine("New isolated DDL fixture: "+database);
        await using(var master=new SqlConnection(builder.ConnectionString)){await master.OpenAsync();await using var command=master.CreateCommand();command.CommandText=$"CREATE DATABASE [{database}]";await command.ExecuteNonQueryAsync();}
        builder.InitialCatalog=database;var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(builder.ConnectionString).Options;
        await using(var baseline=new Baseline(options))
            foreach(var batch in System.Text.RegularExpressions.Regex.Split(baseline.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$"))if(!string.IsNullOrWhiteSpace(batch))await baseline.Database.ExecuteSqlRawAsync(batch);
        await using(var db=new KDContext(options))
        {
            var body=FinalReviewSql.Body(db,FinalReviewSql.PromotionOperations())+"\n"+FinalReviewSql.Body(db,FinalReviewSql.TenderOperations(db));
            try
            {
                await db.Database.ExecuteSqlRawAsync("SET XACT_ABORT ON; BEGIN TRY BEGIN TRANSACTION;\n"+body+"\nTHROW 51990,N'fixture injected postflight failure',1; COMMIT; END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK; THROW; END CATCH;");
                throw new Exception("Injected failure did not abort");
            }
            catch(SqlException e)when(e.Number==51990){}
            await db.Database.OpenConnectionAsync();
            await using(var cmd=db.Database.GetDbConnection().CreateCommand())
            {
                cmd.CommandText="SELECT CASE WHEN COL_LENGTH(N'dbo.tblPromotion',N'MaxTotalUses') IS NULL AND COL_LENGTH(N'dbo.tblPromotion',N'MaxUsesPerCustomer') IS NULL AND OBJECT_ID(N'dbo.tblPromotionUsage') IS NULL AND OBJECT_ID(N'dbo.tblPaymentTender') IS NULL AND OBJECT_ID(N'dbo.tblPaymentMethodAdjustment') IS NULL AND @@TRANCOUNT=0 THEN 1 ELSE 0 END";
                if(Convert.ToInt32(await cmd.ExecuteScalarAsync())!=1)throw new Exception("DDL rollback incomplete");
            }
            await db.Database.CloseConnectionAsync();
            await db.Database.ExecuteSqlRawAsync("SET XACT_ABORT ON; BEGIN TRY BEGIN TRANSACTION;\n"+body+"\nCOMMIT; END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK; THROW; END CATCH;");
        }
        await using(var db=new KDContext(options))
        {
            var status=await PromotionSchema.ReadAsync(db);
            if(!status.Ready||!await TenderStore.AvailableAsync(db))throw new Exception("Final schema mapping mismatch: "+string.Join(",",status.Issues));
        }
        File.WriteAllText("docs/PaymentPromotionBookingDdlEvidence.json",System.Text.Json.JsonSerializer.Serialize(new{Server=builder.DataSource,Database=database,
            ProductionAccess=false,MigrationExecution=false,HistoryWrites=false,Seeder=false,EnsureCreated=false,GeneratedDdlBodies="PASS",
            InjectedFailureRollback="PASS: both limit columns and all three new tables absent; no open transaction",PostCommitReadiness="PASS",FixtureRetained=true},new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS: final EF-generated DDL bodies rollback on injected error, commit/readiness checked on fresh context. No production guards executed on LocalDB.");
    }
    private sealed class Baseline(DbContextOptions<KDContext> options):KDContext(options)
    {
        protected override void OnModelCreating(ModelBuilder m)
        {
            base.OnModelCreating(m);m.Ignore<tblPaymentMethodAdjustment>();m.Ignore<tblPaymentTender>();m.Ignore<tblPromotionUsage>();
            m.Entity<tblPromotion>().Ignore(p=>p.MaxUsesPerCustomer).Ignore(p=>p.MaxTotalUses);
            m.Entity<tblPromotion>().Metadata.RemoveCheckConstraint("CK_tblPromotion_MaxUsesPerCustomer");
            m.Entity<tblPromotion>().Metadata.RemoveCheckConstraint("CK_tblPromotion_MaxTotalUses");
        }
    }
}
