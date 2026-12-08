using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Models;

public partial class KDContext
{
    public DbSet<tblUserBranch> tblUserBranch => Set<tblUserBranch>();
    private static void ConfigureUserBranches(ModelBuilder builder)
    {
        builder.Entity<tblUserBranch>(entity =>
        {
            entity.ToTable("tblUserBranch");
            entity.HasKey(a => new { a.IdUser, a.IdBranch }).HasName("PK_tblUserBranch");
            entity.Property(a => a.IsActive).IsRequired().HasDefaultValue(true);
            entity.Property(a => a.AssignedAtUtc).HasColumnType("datetime2(7)").IsRequired().HasDefaultValueSql("SYSUTCDATETIME()");
            entity.HasOne(a => a.User).WithMany().HasForeignKey(a => a.IdUser).OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_tblUserBranch_tblUser");
            entity.HasOne(a => a.Branch).WithMany().HasForeignKey(a => a.IdBranch).OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_tblUserBranch_tblBranch");
            entity.HasIndex(a => new { a.IdBranch, a.IsActive, a.IdUser }).HasDatabaseName("IX_tblUserBranch_IdBranch_IsActive");
        });
    }
}
