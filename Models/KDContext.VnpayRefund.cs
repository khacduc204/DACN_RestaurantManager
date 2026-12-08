using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace KD_Restaurant.Models;

public partial class KDContext
{
    public DbSet<VnpayRefund> VnpayRefunds => Set<VnpayRefund>();
    public DbSet<VnpayRefundAudit> VnpayRefundAudits => Set<VnpayRefundAudit>();
    internal Guid? VnpayRefundTransitionId { get; set; }
    private static void ConfigureVnpayRefund(ModelBuilder model)
    {
        model.Entity<VnpayRefund>(e=>
        {
            e.ToTable("tblVnpayRefund","dbo",t=>
            {
                t.HasCheckConstraint("CK_tblVnpayRefund_Amount","Amount>0 AND CapturedSnapshot>0 AND Amount<=CapturedSnapshot AND (TransactionType='03' OR (TransactionType='02' AND Amount=CapturedSnapshot))");
                t.HasCheckConstraint("CK_tblVnpayRefund_State","State IN(0,1,2,3) AND TransactionType IN('02','03') AND LEN(RequestId)=32 AND ActorId>0 AND IdOrder>0 AND LEN(LTRIM(RTRIM(Reason)))>=5 AND RequestKey<>'00000000-0000-0000-0000-000000000000'");
                t.HasCheckConstraint("CK_tblVnpayRefund_Success","(State=2 AND CompletedAtUtc IS NOT NULL AND CompletedAtUtc>=CreatedAtUtc AND ProviderTransactionNo IS NOT NULL AND LEN(ProviderTransactionNo)>0 AND ResponseCode IS NOT NULL AND ResponseCode='00' AND TransactionStatus IS NOT NULL AND TransactionStatus='00') OR (State<>2 AND CompletedAtUtc IS NULL)");
            });
            e.HasKey(x=>x.Id);e.Property(x=>x.Id).ValueGeneratedNever();e.HasIndex(x=>x.RequestKey).IsUnique();
            e.HasIndex(x=>x.RequestId).IsUnique();e.HasIndex(x=>new{x.VnpayPaymentId,x.State});
            e.HasIndex(x=>x.ProviderTransactionNo).IsUnique().HasFilter("[ProviderTransactionNo] IS NOT NULL");
            e.Property(x=>x.RequestId).HasMaxLength(32);e.Property(x=>x.TransactionType).HasColumnType("char(2)");
            e.Property(x=>x.Reason).HasMaxLength(500);e.Property(x=>x.ResponseCode).HasColumnType("char(2)");
            e.Property(x=>x.TransactionStatus).HasColumnType("char(2)");e.Property(x=>x.ProviderTransactionNo).HasMaxLength(20);e.Property(x=>x.RowVersion).IsRowVersion();
            e.HasOne<VnpayPayment>().WithMany().HasForeignKey(x=>x.VnpayPaymentId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<OrderPayment>().WithMany().HasForeignKey(x=>new{x.OrderPaymentId,x.IdOrder}).HasPrincipalKey(x=>new{x.Id,x.IdOrder}).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<tblUser>().WithMany().HasForeignKey(x=>x.ActorId).OnDelete(DeleteBehavior.NoAction);
            foreach(var p in e.Metadata.GetProperties().Where(p=>p.Name is not("State" or "CompletedAtUtc" or "ResponseCode" or "TransactionStatus" or "ProviderTransactionNo" or "RowVersion")))p.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        });
        model.Entity<VnpayRefundAudit>(e=>
        {
            e.ToTable("tblVnpayRefundAudit","dbo",t=>t.HasCheckConstraint("CK_tblVnpayRefundAudit_Delta","(Outcome='SUCCEEDED' AND AmountDelta<0) OR (Outcome<>'SUCCEEDED' AND AmountDelta=0)"));
            e.HasKey(x=>x.Id);e.Property(x=>x.Id).ValueGeneratedNever();e.Property(x=>x.Fingerprint).HasColumnType("char(64)");e.Property(x=>x.Outcome).HasMaxLength(40);
            e.HasIndex(x=>new{x.RefundId,x.Fingerprint}).IsUnique();e.HasIndex(x=>x.RefundId).IsUnique().HasFilter("[AmountDelta]<0");
            e.HasOne<VnpayRefund>().WithMany().HasForeignKey(x=>x.RefundId).OnDelete(DeleteBehavior.NoAction);
            foreach(var p in e.Metadata.GetProperties())p.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        });
    }
    private void ProtectVnpayRefunds()
    {
        ChangeTracker.DetectChanges();
        if(ChangeTracker.Entries<VnpayRefund>().Any(e=>e.State==EntityState.Deleted||e.State is EntityState.Added or EntityState.Modified&&e.Entity.Id!=VnpayRefundTransitionId)||
            ChangeTracker.Entries<VnpayRefundAudit>().Any(e=>e.State is EntityState.Deleted or EntityState.Modified||e.State==EntityState.Added&&e.Entity.RefundId!=VnpayRefundTransitionId))
            throw new InvalidOperationException("Refund requests/transitions require the refund service; audit is append-only.");
    }
}
