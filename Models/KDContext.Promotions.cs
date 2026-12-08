using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Models;

public partial class KDContext
{
    private static void ConfigurePromotions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<tblPromotionUsage>(entity =>
        {
            entity.ToTable("tblPromotionUsage", t =>
            {
                t.HasCheckConstraint("CK_tblPromotionUsage_State", "[State] IN (0, 1, 2)");
                t.HasCheckConstraint("CK_tblPromotionUsage_Time", "[UpdatedAtUtc] >= [CreatedAtUtc]");
            });
            entity.HasKey(e => new { e.IdOrder, e.IdPromotion });
            entity.Property(e => e.State).HasConversion<byte>();
            entity.HasIndex(e => new { e.IdPromotion, e.IdCustomer, e.State });
            entity.HasIndex(e => e.IdCustomer);
            entity.HasIndex(e => e.IdOrder).IsUnique().HasFilter("[State] < 2");
            entity.HasOne(e => e.Order).WithMany().HasForeignKey(e => e.IdOrder).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Promotion).WithMany().HasForeignKey(e => e.IdPromotion).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Customer).WithMany().HasForeignKey(e => e.IdCustomer).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<tblPromotion>(entity =>
        {
            entity.ToTable("tblPromotion", table =>
            {
                table.HasCheckConstraint("CK_tblPromotion_Code", "LEN(LTRIM(RTRIM([Code]))) > 0");
                table.HasCheckConstraint("CK_tblPromotion_Name", "LEN(LTRIM(RTRIM([Name]))) > 0");
                table.HasCheckConstraint("CK_tblPromotion_Period", "[StartAtUtc] < [EndAtUtc]");
                table.HasCheckConstraint("CK_tblPromotion_MinOrderAmount", "[MinOrderAmount] >= 0");
                table.HasCheckConstraint("CK_tblPromotion_MaxUsesPerCustomer", "[MaxUsesPerCustomer] IS NULL OR [MaxUsesPerCustomer] > 0");
                table.HasCheckConstraint("CK_tblPromotion_MaxTotalUses", "[MaxTotalUses] IS NULL OR [MaxTotalUses] > 0");
                table.HasCheckConstraint("CK_tblPromotion_MaxDiscountAmount", "[MaxDiscountAmount] IS NULL OR [MaxDiscountAmount] > 0");
                table.HasCheckConstraint("CK_tblPromotion_Discount", DiscountCheck("DiscountType", "PercentValue", "FixedAmount", "MaxDiscountAmount"));
            });
            entity.HasKey(e => e.IdPromotion);
            entity.Property(e => e.IdPromotion).UseIdentityColumn();
            entity.Property(e => e.Code).HasMaxLength(50).UseCollation("Latin1_General_100_CI_AS").IsRequired();
            entity.Property(e => e.Name).HasMaxLength(200).IsRequired();
            entity.Property(e => e.Description).HasMaxLength(1000);
            entity.Property(e => e.DiscountType).HasConversion<byte>();
            entity.Property(e => e.PercentValue).HasPrecision(5, 2);
            entity.Property(e => e.MinOrderAmount).HasDefaultValue(0);
            entity.Property(e => e.IsActive).HasDefaultValue(true);
            entity.Property(e => e.CreatedAtUtc).HasDefaultValueSql("SYSUTCDATETIME()");
            entity.Property(e => e.RowVersion).IsRowVersion();
            entity.HasIndex(e => e.Code).IsUnique();
        });

        modelBuilder.Entity<tblPromotionBranch>(entity =>
        {
            entity.ToTable("tblPromotionBranch");
            entity.HasKey(e => new { e.IdPromotion, e.IdBranch });
            entity.HasIndex(e => new { e.IdBranch, e.IdPromotion });
            entity.HasOne(e => e.Promotion).WithMany(p => p.Branches)
                .HasForeignKey(e => e.IdPromotion).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Branch).WithMany()
                .HasForeignKey(e => e.IdBranch).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<tblOrderPromotion>(entity =>
        {
            entity.ToTable("tblOrderPromotion", table =>
            {
                table.HasCheckConstraint("CK_tblOrderPromotion_Code", "LEN(LTRIM(RTRIM([PromotionCodeSnapshot]))) > 0");
                table.HasCheckConstraint("CK_tblOrderPromotion_Name", "LEN(LTRIM(RTRIM([PromotionNameSnapshot]))) > 0");
                table.HasCheckConstraint("CK_tblOrderPromotion_EligibleAmount", "[EligibleAmount] > 0 AND [MinOrderAmountSnapshot] >= 0 AND [EligibleAmount] >= [MinOrderAmountSnapshot]");
                table.HasCheckConstraint("CK_tblOrderPromotion_DiscountAmount", "[DiscountAmount] > 0 AND [DiscountAmount] <= [EligibleAmount]");
                table.HasCheckConstraint("CK_tblOrderPromotion_MaxDiscountAmount", "[MaxDiscountAmountSnapshot] IS NULL OR ([MaxDiscountAmountSnapshot] > 0 AND [DiscountAmount] <= [MaxDiscountAmountSnapshot])");
                table.HasCheckConstraint("CK_tblOrderPromotion_Discount", DiscountCheck("DiscountTypeSnapshot", "PercentValueSnapshot", "FixedAmountSnapshot", "MaxDiscountAmountSnapshot"));
                table.HasCheckConstraint("CK_tblOrderPromotion_QuotePeriod", "[QuoteExpiresAtUtc] > [AppliedAtUtc]");
                table.HasCheckConstraint("CK_tblOrderPromotion_ConfirmedAt", "[ConfirmedAtUtc] IS NULL OR [ConfirmedAtUtc] >= [AppliedAtUtc]");
            });
            // The shared primary key is also the uniqueness guarantee for one promotion per Order.
            entity.HasKey(e => e.IdOrder);
            entity.Property(e => e.IdOrder).ValueGeneratedNever();
            entity.Property(e => e.PromotionCodeSnapshot).HasMaxLength(50).IsRequired();
            entity.Property(e => e.PromotionNameSnapshot).HasMaxLength(200).IsRequired();
            entity.Property(e => e.DiscountTypeSnapshot).HasConversion<byte>();
            entity.Property(e => e.PercentValueSnapshot).HasPrecision(5, 2);
            entity.Property(e => e.RowVersion).IsRowVersion();
            entity.HasIndex(e => e.IdPromotion);
            entity.HasIndex(e => e.IdBranchSnapshot);
            entity.HasOne(e => e.Order).WithOne(o => o.Promotion)
                .HasForeignKey<tblOrderPromotion>(e => e.IdOrder).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Promotion).WithMany(p => p.OrderPromotions)
                .HasForeignKey(e => e.IdPromotion).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.BranchSnapshot).WithMany()
                .HasForeignKey(e => e.IdBranchSnapshot).OnDelete(DeleteBehavior.Restrict);
        });
        // Financial readers must never silently price an Order without its persisted snapshot.
        modelBuilder.Entity<tblOrder>().Navigation(o => o.Promotion).AutoInclude();
    }

    // Explicit null predicates prevent SQL CHECK's UNKNOWN result from accepting missing values.
    private static string DiscountCheck(string type, string percent, string amount, string cap) =>
        $"([{type}] = 1 AND [{percent}] IS NOT NULL AND [{percent}] > 0 AND [{percent}] <= 100 AND [{amount}] IS NULL) OR " +
        $"([{type}] = 2 AND [{amount}] IS NOT NULL AND [{amount}] > 0 AND [{percent}] IS NULL AND [{cap}] IS NULL)";
}
