using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace KD_Restaurant.Models;

public partial class KDContext
{
    public DbSet<VnpayPayment> VnpayPayments => Set<VnpayPayment>();
    public DbSet<VnpayIpnEvent> VnpayIpnEvents => Set<VnpayIpnEvent>();
    internal Guid? VnpayTransitionPaymentId { get; set; }
    private static void ConfigureVnpay(ModelBuilder model)
    {
        model.Entity<VnpayPayment>(e=>
        {
            e.ToTable("tblVnpayPayment","dbo",t=>
            {
                t.HasCheckConstraint("CK_tblVnpayPayment_Money","Amount>0 AND Currency='VND'");
                t.HasCheckConstraint("CK_tblVnpayPayment_State","State IN(0,1,2,3,4,5) AND ExpiresAtUtc>CreatedAtUtc AND Environment IN('Sandbox','Production')");
                t.HasCheckConstraint("CK_tblVnpayPayment_Success","(State=2 AND ConfirmedAtUtc IS NOT NULL AND IpnReceivedAtUtc IS NOT NULL AND TransactionNo IS NOT NULL AND ResponseCode IS NOT NULL AND TransactionStatus IS NOT NULL AND ResponseCode='00' AND TransactionStatus='00') OR (State<>2 AND ConfirmedAtUtc IS NULL)");
            });
            e.HasKey(p=>p.Id);e.Property(p=>p.Id).ValueGeneratedNever();
            e.HasIndex(p=>p.OrderPaymentId).IsUnique();e.HasIndex(p=>p.TxnRef).IsUnique();
            e.HasIndex(p=>new{p.Environment,p.TmnCode,p.TransactionNo}).IsUnique().HasFilter("[TransactionNo] IS NOT NULL");
            e.HasIndex(p=>new{p.IdOrder,p.State});
            e.Property(p=>p.TxnRef).HasMaxLength(32);e.Property(p=>p.TmnCode).HasMaxLength(8);
            e.Property(p=>p.Environment).HasMaxLength(10);e.Property(p=>p.Currency).HasColumnType("char(3)");
            e.Property(p=>p.TransactionNo).HasMaxLength(20);e.Property(p=>p.OrderInfo).HasMaxLength(255);
            e.Property(p=>p.ResponseCode).HasColumnType("char(2)");e.Property(p=>p.TransactionStatus).HasColumnType("char(2)");
            e.Property(p=>p.ReviewReason).HasMaxLength(100);e.Property(p=>p.RowVersion).IsRowVersion();
            e.HasOne(p=>p.Payment).WithMany().HasForeignKey(p=>new{p.OrderPaymentId,p.IdOrder}).HasPrincipalKey(p=>new{p.Id,p.IdOrder}).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<tblUser>().WithMany().HasForeignKey(p=>p.CustomerUserId).OnDelete(DeleteBehavior.NoAction);
            foreach(var name in new[]{"OrderPaymentId","IdOrder","CustomerUserId","TxnRef","TmnCode","Environment","OrderInfo","Amount","Currency","CreatedAtUtc","ExpiresAtUtc"})
                e.Property(name).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        });
        model.Entity<VnpayIpnEvent>(e=>
        {
            e.ToTable("tblVnpayIpnEvent","dbo",t=>t.HasCheckConstraint("CK_tblVnpayIpnEvent_Amount","AmountMinor>=0"));
            e.HasKey(p=>p.Id);e.Property(p=>p.Id).ValueGeneratedNever();
            e.Property(p=>p.Fingerprint).HasColumnType("char(64)");e.Property(p=>p.TransactionNo).HasMaxLength(20);
            e.Property(p=>p.ResponseCode).HasColumnType("char(2)");e.Property(p=>p.TransactionStatus).HasColumnType("char(2)");
            e.Property(p=>p.Outcome).HasMaxLength(100);e.HasIndex(p=>new{p.VnpayPaymentId,p.Fingerprint}).IsUnique();
            e.HasOne<VnpayPayment>().WithMany().HasForeignKey(p=>p.VnpayPaymentId).OnDelete(DeleteBehavior.NoAction);
            foreach(var p in e.Metadata.GetProperties())p.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        });
    }
}
