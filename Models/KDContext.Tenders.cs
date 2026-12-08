using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Models;

public partial class KDContext
{
    public DbSet<tblPaymentTender> PaymentTenders => Set<tblPaymentTender>();
    public DbSet<tblPaymentMethodAdjustment> PaymentMethodAdjustments => Set<tblPaymentMethodAdjustment>();
    private static void ConfigureTenders(ModelBuilder model)
    {
        model.Entity<tblPaymentTender>(e =>
        {
            e.ToTable("tblPaymentTender", t =>
            {
                t.HasCheckConstraint("CK_tblPaymentTender_Money", "[Amount] > 0 AND [GoodsSnapshot] >= 0 AND [PromotionSnapshot] >= 0 AND [RedeemSnapshot] >= 0 AND [PointsSnapshot] >= 0 AND [PayableSnapshot] = CAST([GoodsSnapshot] AS bigint) - [PromotionSnapshot] - [RedeemSnapshot] AND [PayableSnapshot] >= [Amount]");
                t.HasCheckConstraint("CK_tblPaymentTender_State", "[State] IN (0,1,2,3,4) AND [Method] IN (0,1) AND [IsTest] = 1");
                t.HasCheckConstraint("CK_tblPaymentTender_Time", "([State] = 1 AND [SucceededAtUtc] IS NOT NULL AND [SucceededAtUtc] >= [CreatedAtUtc]) OR ([State] <> 1 AND [SucceededAtUtc] IS NULL)");
            });
            e.HasKey(p => p.Id); e.Property(p => p.Id).ValueGeneratedNever();
            e.HasAlternateKey(p => new { p.Id, p.IdOrder });
            e.Property(p => p.Reference).HasMaxLength(80).IsRequired(); e.Property(p => p.RowVersion).IsRowVersion();
            e.Property(p => p.Method).HasConversion<byte>(); e.Property(p => p.State).HasConversion<byte>();
            e.HasIndex(p => new { p.RequestKey, p.Method }).IsUnique(); e.HasIndex(p => p.Reference).IsUnique();
            e.HasIndex(p => new { p.IdOrder, p.State });
            e.HasOne(p => p.Order).WithMany().HasForeignKey(p => p.IdOrder).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(p => p.Actor).WithMany().HasForeignKey(p => p.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            foreach (var property in new[] { nameof(tblPaymentTender.IdOrder), nameof(tblPaymentTender.Amount), nameof(tblPaymentTender.Method),
                nameof(tblPaymentTender.RequestKey), nameof(tblPaymentTender.Reference), nameof(tblPaymentTender.IsTest), nameof(tblPaymentTender.CreatedAtUtc),
                nameof(tblPaymentTender.CreatedByUserId), nameof(tblPaymentTender.GoodsSnapshot), nameof(tblPaymentTender.PromotionSnapshot),
                nameof(tblPaymentTender.RedeemSnapshot), nameof(tblPaymentTender.PointsSnapshot), nameof(tblPaymentTender.PayableSnapshot) })
                e.Property(property).Metadata.SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Throw);
        });
        model.Entity<tblPaymentMethodAdjustment>(e =>
        {
            e.ToTable("tblPaymentMethodAdjustment", t =>
            {
                t.HasCheckConstraint("CK_tblPaymentMethodAdjustment_Values", "[Amount] > 0 AND [Revision] > 0 AND [BeforeMethod] IN (0,1) AND [AfterMethod] IN (0,1) AND [BeforeMethod] <> [AfterMethod] AND [BeforeState] = 1 AND [AfterState] = 1 AND LEN(LTRIM(RTRIM([Reason]))) > 0");
            });
            e.HasKey(p => p.Id); e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Reason).HasMaxLength(500).IsRequired(); e.Property(p => p.EvidenceReference).HasMaxLength(200);
            e.Property(p => p.BeforeMethod).HasConversion<byte>(); e.Property(p => p.AfterMethod).HasConversion<byte>();
            e.Property(p => p.BeforeState).HasConversion<byte>(); e.Property(p => p.AfterState).HasConversion<byte>();
            e.HasIndex(p => p.RequestKey).IsUnique(); e.HasIndex(p => new { p.PaymentId, p.Revision }).IsUnique(); e.HasIndex(p => p.IdOrder);
            e.HasOne(p => p.Payment).WithMany().HasForeignKey(p => new { p.PaymentId, p.IdOrder })
                .HasPrincipalKey(p => new { p.Id, p.IdOrder }).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(p => p.Order).WithMany().HasForeignKey(p => p.IdOrder).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(p => p.Actor).WithMany().HasForeignKey(p => p.ActorId).OnDelete(DeleteBehavior.Restrict);
            foreach (var property in e.Metadata.GetProperties())
                property.SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Throw);
        });
    }
}
