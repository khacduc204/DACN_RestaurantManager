using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace KD_Restaurant.Models;

public partial class KDContext
{
    public DbSet<OrderPayment> OrderPayments => Set<OrderPayment>();
    public DbSet<OrderPaymentAdjustment> OrderPaymentAdjustments => Set<OrderPaymentAdjustment>();
    internal HashSet<int> LedgerCustomerCancellationOrderIds { get; } = [];
    internal int? LedgerCheckoutMethodOrderId { get; set; }
    internal int? LedgerSettlementOrderId { get; set; }
    private static void ConfigurePaymentLedger(ModelBuilder model)
    {
        model.Entity<OrderPayment>(e=>
        {
            e.ToTable("tblOrderPayment","dbo",t=>
            {
                t.HasCheckConstraint("CK_tblOrderPayment_Money","Amount>0 AND GoodsSnapshot>=0 AND DeliveryFeeSnapshot>=0 AND PromotionSnapshot>=0 AND RedeemSnapshot>=0 AND PointsSnapshot>=0 AND CAST(PromotionSnapshot AS bigint)+RedeemSnapshot<=GoodsSnapshot AND PayableSnapshot=CAST(GoodsSnapshot AS bigint)-PromotionSnapshot-RedeemSnapshot+DeliveryFeeSnapshot AND Amount<=PayableSnapshot AND Currency='VND'");
                t.HasCheckConstraint("CK_tblOrderPayment_Codes","Status IN(0,1,2,3,4,5) AND ((PaymentMethod IN(0,1) AND PaymentProvider=0) OR (PaymentMethod=2 AND PaymentProvider=1))");
                t.HasCheckConstraint("CK_tblOrderPayment_Confirmation","(Status=1 AND ConfirmedAtUtc IS NOT NULL AND ConfirmedAtUtc>=CreatedAtUtc) OR (Status<>1 AND ConfirmedAtUtc IS NULL)");
                t.HasCheckConstraint("CK_tblOrderPayment_BankEvidence","PaymentMethod<>1 OR LEN(LTRIM(RTRIM(COALESCE(Evidence,''))))>0");
            });
            e.HasKey(p=>p.Id);e.Property(p=>p.Id).ValueGeneratedNever();
            e.Property(p=>p.DeliveryFeeSnapshot).HasDefaultValue(0);
            e.HasAlternateKey(p=>new{p.Id,p.IdOrder});
            e.HasIndex(p=>p.RequestIdempotencyKey).IsUnique();e.HasIndex(p=>new{p.IdOrder,p.Status});
            e.Property(p=>p.Currency).HasColumnType("char(3)");e.Property(p=>p.Evidence).HasMaxLength(200);
            e.Property(p=>p.RowVersion).IsRowVersion();
            e.HasOne(p=>p.Order).WithMany().HasForeignKey(p=>p.IdOrder).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<tblUser>().WithMany().HasForeignKey(p=>p.ActorId).OnDelete(DeleteBehavior.NoAction);
            foreach(var p in e.Metadata.GetProperties())
                if(p.Name is not (nameof(OrderPayment.Status) or nameof(OrderPayment.ConfirmedAtUtc) or nameof(OrderPayment.RowVersion) or nameof(OrderPayment.IsDisputed) or nameof(OrderPayment.RefundedAtUtc) or nameof(OrderPayment.ReconciledAtUtc) or nameof(OrderPayment.ClosedAtUtc)))
                    p.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        });
        model.Entity<OrderPaymentAdjustment>(e=>
        {
            e.ToTable("tblOrderPaymentAdjustment","dbo",t=>
            {
                t.HasCheckConstraint("CK_tblOrderPaymentAdjustment_Values","Amount>0 AND Revision>0 AND BeforeMethod IN(0,1) AND AfterMethod IN(0,1) AND BeforeMethod<>AfterMethod AND LEN(LTRIM(RTRIM(Reason)))>0 AND LEN(LTRIM(RTRIM(Evidence)))>0");
                t.HasCheckConstraint("CK_tblOrderPaymentAdjustment_Window","AdjustedAtUtc>=OriginalConfirmedAtUtc AND AdjustedAtUtc<=DATEADD(minute,60,OriginalConfirmedAtUtc)");
            });
            e.HasKey(p=>p.Id);e.Property(p=>p.Id).ValueGeneratedNever();
            e.HasIndex(p=>p.RequestIdempotencyKey).IsUnique();e.HasIndex(p=>new{p.IdOrderPayment,p.Revision}).IsUnique();
            e.HasIndex(p=>new{p.IdOrder,p.AdjustedAtUtc});
            e.Property(p=>p.Reason).HasMaxLength(500).IsRequired();e.Property(p=>p.Evidence).HasMaxLength(200).IsRequired();
            e.HasOne(p=>p.Payment).WithMany().HasForeignKey(p=>new{p.IdOrderPayment,p.IdOrder}).HasPrincipalKey(p=>new{p.Id,p.IdOrder}).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<tblUser>().WithMany().HasForeignKey(p=>p.ActorId).OnDelete(DeleteBehavior.NoAction);
            foreach(var p in e.Metadata.GetProperties())p.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        });
    }
}
