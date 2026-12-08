using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using KD_Restaurant.Utilities;

namespace KD_Restaurant.Models;
public partial class KDContext
{
    public DbSet<tblBranchDeliverySetting> BranchDeliverySettings=>Set<tblBranchDeliverySetting>();
    public DbSet<tblOrderDelivery> OrderDeliveries=>Set<tblOrderDelivery>();
    public DbSet<tblOrderDeliveryEvent> OrderDeliveryEvents=>Set<tblOrderDeliveryEvent>();
    private static void ConfigureDelivery(ModelBuilder m)
    {
        m.Entity<tblOrder>(e=>{
            e.Property(o=>o.OrderType).HasConversion<byte>().HasDefaultValue(OrderType.DineIn);
            e.Property(o=>o.DeliveryFeeAmount).HasDefaultValue(0);
            e.Property(o=>o.OrderType).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
            e.ToTable("tblOrder",t=>t.HasCheckConstraint("CK_tblOrder_Delivery","OrderType IN(1,2) AND DeliveryFeeAmount>=0 AND ((OrderType=1 AND DeliveryFeeAmount=0) OR (OrderType=2 AND IdBooking IS NULL AND IdTable IS NULL))"));
            e.Navigation(o=>o.Delivery).AutoInclude();
        });
        m.Entity<tblBranchDeliverySetting>(e=>{
            e.ToTable("tblBranchDeliverySetting","dbo",t=>t.HasCheckConstraint("CK_tblBranchDeliverySetting_Money","FlatFee>=0 AND (FreeShippingThreshold IS NULL OR FreeShippingThreshold>=0)"));
            e.HasKey(x=>x.IdBranch);e.Property(x=>x.IdBranch).ValueGeneratedNever();
            e.Property(x=>x.IsEnabled).HasDefaultValue(false);e.Property(x=>x.FlatFee).HasDefaultValue(0);
            e.Property(x=>x.UpdatedAtUtc).HasDefaultValueSql("SYSUTCDATETIME()");e.Property(x=>x.RowVersion).IsRowVersion();
            e.HasOne(x=>x.Branch).WithMany().HasForeignKey(x=>x.IdBranch).OnDelete(DeleteBehavior.NoAction);
        });
        m.Entity<tblOrderDelivery>(e=>{
            e.ToTable("tblOrderDelivery","dbo",t=>{
                t.HasCheckConstraint("CK_tblOrderDelivery_Codes","State IN(1,2,3,4,5,6,7) AND PaymentChoice IN(1,2)");
                t.HasCheckConstraint("CK_tblOrderDelivery_Schedule","(Mode=1 AND ScheduledForUtc IS NULL) OR (Mode=2 AND ScheduledForUtc IS NOT NULL)");
                t.HasCheckConstraint("CK_tblOrderDelivery_Contact","LEN(LTRIM(RTRIM(RecipientName)))>0 AND LEN(LTRIM(RTRIM(Phone)))>0 AND LEN(LTRIM(RTRIM(Address)))>0");
                t.HasCheckConstraint("CK_tblOrderDelivery_Fee","FlatFeeSnapshot>=0 AND FeeBasisSnapshot>=0 AND (FreeShippingThresholdSnapshot IS NULL OR FreeShippingThresholdSnapshot>=0)");
            });
            e.HasKey(x=>x.IdOrder);e.Property(x=>x.IdOrder).ValueGeneratedNever();
            e.Property(x=>x.RecipientName).HasMaxLength(200);e.Property(x=>x.Phone).HasMaxLength(30);
            e.Property(x=>x.Address).HasMaxLength(1000);e.Property(x=>x.Note).HasMaxLength(1000);
            e.Property(x=>x.Mode).HasConversion<byte>();e.Property(x=>x.PaymentChoice).HasConversion<byte>();e.Property(x=>x.State).HasConversion<byte>();
            e.Property(x=>x.CreatedAtUtc).HasDefaultValueSql("SYSUTCDATETIME()");e.Property(x=>x.RowVersion).IsRowVersion();
            e.HasIndex(x=>new{x.IdBranch,x.State,x.ScheduledForUtc});
            e.HasOne(x=>x.Order).WithOne(x=>x.Delivery).HasForeignKey<tblOrderDelivery>(x=>x.IdOrder).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x=>x.Branch).WithMany().HasForeignKey(x=>x.IdBranch).OnDelete(DeleteBehavior.NoAction);
            foreach(var p in e.Metadata.GetProperties())if(p.Name is not(nameof(tblOrderDelivery.State) or nameof(tblOrderDelivery.UpdatedAtUtc) or nameof(tblOrderDelivery.RowVersion)))p.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        });
        m.Entity<tblOrderDeliveryEvent>(e=>{
            e.ToTable("tblOrderDeliveryEvent","dbo",t=>{
                t.HasCheckConstraint("CK_tblOrderDeliveryEvent_State","ToState IN(1,2,3,4,5,6,7) AND (FromState IS NULL OR (FromState IN(1,2,3,4,5,6,7) AND FromState<>ToState))");
                t.HasCheckConstraint("CK_tblOrderDeliveryEvent_Reason","ToState NOT IN(6,7) OR LEN(LTRIM(RTRIM(COALESCE(Reason,''))))>0");
            });
            e.HasKey(x=>x.Id);e.Property(x=>x.FromState).HasConversion<byte>();e.Property(x=>x.ToState).HasConversion<byte>();
            e.Property(x=>x.Reason).HasMaxLength(500);e.Property(x=>x.OccurredAtUtc).HasDefaultValueSql("SYSUTCDATETIME()");
            e.HasIndex(x=>x.RequestKey).IsUnique();e.HasIndex(x=>new{x.IdOrder,x.OccurredAtUtc,x.Id});e.HasIndex(x=>x.ActorUserId);
            e.HasOne(x=>x.Delivery).WithMany().HasForeignKey(x=>x.IdOrder).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<tblUser>().WithMany().HasForeignKey(x=>x.ActorUserId).OnDelete(DeleteBehavior.NoAction);
            foreach(var p in e.Metadata.GetProperties())p.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        });
        m.Entity<tblPromotion>().Property(x=>x.OrderTypeScope).HasDefaultValue((byte)1);
        m.Entity<tblPromotion>().ToTable("tblPromotion",t=>t.HasCheckConstraint("CK_tblPromotion_OrderTypeScope","OrderTypeScope IN(1,2,3)"));
        m.Entity<tblOrderPromotion>().Property(x=>x.OrderTypeScopeSnapshot).HasDefaultValue((byte)1);
        m.Entity<tblOrderPromotion>().ToTable("tblOrderPromotion",t=>t.HasCheckConstraint("CK_tblOrderPromotion_OrderTypeScope","OrderTypeScopeSnapshot IN(1,2,3)"));
    }
    private async Task ProtectDeliveryAsync()
    {
        if(ChangeTracker.Entries<tblOrderDeliveryEvent>().Any(e=>e.State is EntityState.Modified or EntityState.Deleted)||
            ChangeTracker.Entries<tblOrderDelivery>().Any(e=>e.State==EntityState.Deleted))throw new OrderValueException("Không sửa/xóa lịch sử giao hàng.");
        foreach(var e in ChangeTracker.Entries<tblOrder>().Where(e=>e.State is EntityState.Added or EntityState.Modified))
        {
            DeliveryMoney.AssertKind(e.Entity);
            if(e.Entity.OrderType==OrderType.Delivery)
            {
                if(Database.CurrentTransaction==null)throw new OrderValueException("Đơn giao hàng cần transaction.");
                DeliveryMoney.AssertSnapshot(e.Entity);
            }
        }
        foreach(var e in ChangeTracker.Entries<tblOrderDelivery>())
        {
            if(e.State==EntityState.Modified&&e.Property(x=>x.State).IsModified)
            {
                var before=e.Property(x=>x.State).OriginalValue;
                if(Database.CurrentTransaction==null||!ChangeTracker.Entries<tblOrderDeliveryEvent>().Any(a=>a.State==EntityState.Added&&a.Entity.IdOrder==e.Entity.IdOrder&&a.Entity.FromState==before&&a.Entity.ToState==e.Entity.State))
                    throw new OrderValueException("Đổi trạng thái giao hàng cần audit trong cùng transaction.");
            }
            if(e.State==EntityState.Added&&(!ChangeTracker.Entries<tblOrder>().Any(o=>o.Entity.OrderType==OrderType.Delivery&&ReferenceEquals(o.Entity.Delivery,e.Entity))||Database.CurrentTransaction==null))
                throw new OrderValueException("Delivery phải thuộc Order giao hàng hợp lệ trong transaction.");
            if(e.State==EntityState.Added)
            {
                if(e.Entity.State!=DeliveryState.AwaitingAcceptance)throw new OrderValueException("Đơn giao mới phải chờ tiếp nhận.");
                var policy=await BranchDeliverySettings.AsNoTracking().SingleOrDefaultAsync(p=>p.IdBranch==e.Entity.IdBranch&&p.Branch.IsActive&&p.IsEnabled);
                if(policy==null||policy.FlatFee!=e.Entity.FlatFeeSnapshot||policy.FreeShippingThreshold!=e.Entity.FreeShippingThresholdSnapshot)
                    throw new OrderValueException("Phí giao phải lấy từ cấu hình chi nhánh đang hoạt động.");
                if(!ChangeTracker.Entries<tblOrderDeliveryEvent>().Any(a=>a.State==EntityState.Added&&ReferenceEquals(a.Entity.Delivery,e.Entity)&&a.Entity.FromState==null&&a.Entity.ToState==e.Entity.State))
                    throw new OrderValueException("Thiếu lịch sử khởi tạo Delivery trong transaction.");
            }
        }
    }
}
