using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Models;
public partial class KDContext
{
    public DbSet<tblCombo> Combos => Set<tblCombo>();
    public DbSet<tblComboItem> ComboItems => Set<tblComboItem>();
    public DbSet<tblComboBranch> ComboBranches => Set<tblComboBranch>();
    public DbSet<tblOrderComboComponent> OrderComboComponents => Set<tblOrderComboComponent>();
    private static void ConfigureCombos(ModelBuilder model)
    {
        model.Entity<tblCombo>(e=>{
            e.ToTable("tblCombo","dbo",t=>{t.HasCheckConstraint("CK_tblCombo_Price","Price>0");t.HasCheckConstraint("CK_tblCombo_Name","LEN(LTRIM(RTRIM(Name)))>0");t.HasCheckConstraint("CK_tblCombo_OrderTypeScope","OrderTypeScope IN(1,2,3)");});
            e.Property(x=>x.OrderTypeScope).HasDefaultValue((byte)3);
            e.HasKey(x=>x.IdCombo);e.Property(x=>x.Name).HasMaxLength(200);e.Property(x=>x.Description).HasMaxLength(1000);
            e.Property(x=>x.Image).HasMaxLength(500);e.Property(x=>x.RowVersion).IsRowVersion();
            e.Property(x=>x.IsActive).HasDefaultValue(true);e.Property(x=>x.ApplyToAllBranches).HasDefaultValue(true);
            e.Property(x=>x.CreatedAtUtc).HasDefaultValueSql("SYSUTCDATETIME()");
        });
        model.Entity<tblComboItem>(e=>{
            e.ToTable("tblComboItem","dbo",t=>t.HasCheckConstraint("CK_tblComboItem_Quantity","Quantity>0"));
            e.HasKey(x=>new{x.IdCombo,x.IdMenuItem});e.HasIndex(x=>x.IdMenuItem);
            e.HasOne(x=>x.Combo).WithMany(x=>x.Items).HasForeignKey(x=>x.IdCombo).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x=>x.MenuItem).WithMany().HasForeignKey(x=>x.IdMenuItem).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<tblComboBranch>(e=>{
            e.ToTable("tblComboBranch","dbo");e.HasKey(x=>new{x.IdCombo,x.IdBranch});e.HasIndex(x=>new{x.IdBranch,x.IdCombo});
            e.HasOne(x=>x.Combo).WithMany(x=>x.Branches).HasForeignKey(x=>x.IdCombo).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x=>x.Branch).WithMany().HasForeignKey(x=>x.IdBranch).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<tblOrderComboComponent>(e=>{
            e.ToTable("tblOrderComboComponent","dbo",t=>{
                t.HasCheckConstraint("CK_tblOrderComboComponent_Quantity","QuantityPerCombo>0");
                t.HasCheckConstraint("CK_tblOrderComboComponent_Cost","UnitCostSnapshot IS NULL OR UnitCostSnapshot>=0");});
            e.HasKey(x=>new{x.OrderDetailId,x.IdMenuItem});e.Property(x=>x.MenuItemNameSnapshot).HasMaxLength(200);
            e.Property(x=>x.UnitCostSnapshot).HasPrecision(10,0);
            e.HasOne(x=>x.OrderDetail).WithMany(x=>x.ComboComponents).HasForeignKey(x=>x.OrderDetailId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<tblMenuItem>().WithMany().HasForeignKey(x=>x.IdMenuItem).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<tblOrder_detail>(e=>{
            e.Property(x=>x.ComboNameSnapshot).HasMaxLength(200);
            e.HasOne<tblCombo>().WithMany().HasForeignKey(x=>x.IdCombo).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x=>x.IdCombo);e.Navigation(x=>x.ComboComponents).AutoInclude();
        });
        model.Entity<tblPromotion>().Property(x=>x.ProductScope).HasDefaultValue((byte)1);
        model.Entity<tblPromotion>().ToTable("tblPromotion",t=>t.HasCheckConstraint("CK_tblPromotion_ProductScope","ProductScope IN(1,2,3)"));
        model.Entity<tblOrderPromotion>().Property(x=>x.ProductScopeSnapshot).HasDefaultValue((byte)1);
        model.Entity<tblOrderPromotion>().ToTable("tblOrderPromotion",t=>t.HasCheckConstraint("CK_tblOrderPromotion_ProductScope","ProductScopeSnapshot IN(1,2,3)"));
    }
}
