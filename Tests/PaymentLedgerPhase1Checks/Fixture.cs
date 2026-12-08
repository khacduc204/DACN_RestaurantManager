using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

sealed class LedgerFixture(DbContextOptions<KDContext> options):KDContext(options)
{
    public bool FailAfterReceipt {get;init;}
    public override async Task<int> SaveChangesAsync(bool accept,CancellationToken ct=default)
    {
        var fail=FailAfterReceipt&&ChangeTracker.Entries<OrderPayment>().Any(p=>p.State==EntityState.Added);
        var result=await base.SaveChangesAsync(accept,ct);if(fail)throw new InvalidOperationException("Isolated injected receipt failure before commit");return result;
    }
    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);model.Entity<tblOrder_cancelled>().ToTable("tblOrder_cancelled",t=>t.ExcludeFromMigrations(false));
        foreach(var t in new[]{typeof(tblRole),typeof(tblUser),typeof(tblCustomer),typeof(tblBranch),typeof(tblArea),typeof(tblTable),typeof(tblBooking_status),typeof(tblTable_status)})
            foreach(var p in model.Entity(t).Metadata.FindPrimaryKey()!.Properties){p.ValueGenerated=ValueGenerated.Never;p.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);}
    }
}
sealed class FixtureClock:TimeProvider
{
    public DateTimeOffset Now{get;set;}=DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow()=>Now;
}
sealed class NoNetworkMomo:IMomoPaymentService
{
    public string PartnerCode=>"fixture";
    public bool ValidateCallback(MomoCallbackModel c)=>c.PartnerCode==PartnerCode;
    public string? ConfigurationError()=>null;
    public Task<MomoQueryResult?> QueryPaymentAsync(string id,CancellationToken ct=default)=>throw new Exception("Provider network forbidden");
    public Task<MomoPaymentResult> CreatePaymentAsync(MomoPaymentRequest r,CancellationToken ct=default)=>throw new Exception("Provider network forbidden");
}
