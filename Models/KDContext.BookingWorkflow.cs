using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
namespace KD_Restaurant.Models;
public partial class KDContext
{
    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        base.ConfigureConventions(builder);
        builder.Conventions.Replace<ForeignKeyIndexConvention>(services=>new BookingWorkflowForeignKeyIndexes(services.GetRequiredService<ProviderConventionSetBuilderDependencies>()));
    }
    private sealed class BookingWorkflowForeignKeyIndexes(ProviderConventionSetBuilderDependencies dependencies):ForeignKeyIndexConvention(dependencies)
    {
        protected override IConventionIndex? CreateIndex(IReadOnlyList<IConventionProperty> properties,bool unique,IConventionEntityTypeBuilder builder)
        {
            if(builder.Metadata.ClrType==typeof(tblBookingRefundRequest)&&properties.Count==1&&
                properties[0].Name is nameof(tblBookingRefundRequest.RequestedByUserId) or nameof(tblBookingRefundRequest.ProcessedByUserId))return null;
            return base.CreateIndex(properties,unique,builder);
        }
    }
    public DbSet<tblBookingConfirmation> BookingConfirmations => Set<tblBookingConfirmation>();
    public DbSet<tblBookingRefundRequest> BookingRefundRequests => Set<tblBookingRefundRequest>();
    public DbSet<tblBookingEmailOutbox> BookingEmailOutbox => Set<tblBookingEmailOutbox>();
    private static void ConfigureBookingWorkflow(ModelBuilder model)
    {
        model.Entity<tblBookingConfirmation>(e=>{
            e.ToTable("tblBookingConfirmation","dbo"); e.HasKey(x=>x.BookingId);
            e.Property(x=>x.BookingId).ValueGeneratedNever();
            e.Property(x=>x.ConfirmedAtUtc).HasColumnType("datetime2(7)");
            e.HasOne<tblBooking>().WithOne().HasForeignKey<tblBookingConfirmation>(x=>x.BookingId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_tblBookingConfirmation_Booking");
            e.HasOne<tblTable>().WithMany().HasForeignKey(x=>x.FirstTableId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_tblBookingConfirmation_Table");
            e.HasOne<tblUser>().WithMany().HasForeignKey(x=>x.ConfirmedByUserId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_tblBookingConfirmation_User");
            e.HasIndex(x=>new{x.ConfirmedByUserId,x.ConfirmedAtUtc}).HasDatabaseName("IX_tblBookingConfirmation_Actor_Time");
            e.HasIndex(x=>x.FirstTableId).HasDatabaseName("IX_tblBookingConfirmation_Table");
        });
        model.Entity<tblBookingRefundRequest>(e=>{
            e.ToTable("tblBookingRefundRequest","dbo",t=>{
                t.HasCheckConstraint("CK_tblBookingRefundRequest_Amount","RequestedAmount>0 AND CapturedAmountSnapshot>0 AND RequestedAmount<=CapturedAmountSnapshot");
                t.HasCheckConstraint("CK_tblBookingRefundRequest_Source","RequestSource IN(1,3) AND GuestGrantFingerprint IS NULL AND ((RequestSource=1 AND RequestedByUserId IS NOT NULL) OR (RequestSource=3 AND RequestedByUserId IS NULL))");
                t.HasCheckConstraint("CK_tblBookingRefundRequest_Status","Status IN(0,1,2)");
                t.HasCheckConstraint("CK_tblBookingRefundRequest_Processing","(Status=0 AND ProcessedAtUtc IS NULL AND ProcessedByUserId IS NULL) OR (Status IN(1,2) AND ProcessedAtUtc IS NOT NULL AND ProcessedByUserId IS NOT NULL AND ProcessedAtUtc>=RequestedAtUtc)");
            }); e.HasKey(x=>x.Id); e.Property(x=>x.Id).ValueGeneratedNever();
            e.HasAlternateKey(x=>x.MomoPaymentId).HasName("UQ_tblBookingRefundRequest_Payment");
            e.Property(x=>x.GuestGrantFingerprint).HasColumnType("binary(32)"); e.Property(x=>x.Note).HasMaxLength(500);
            e.Property(x=>x.RowVersion).IsRowVersion();
            e.HasOne<tblBooking>().WithMany().HasForeignKey(x=>x.BookingId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_tblBookingRefundRequest_Booking");
            e.HasOne<tblMomoPayment>().WithOne().HasForeignKey<tblBookingRefundRequest>(x=>x.MomoPaymentId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_tblBookingRefundRequest_Payment");
            e.HasOne<tblUser>().WithMany().HasForeignKey(x=>x.RequestedByUserId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_tblBookingRefundRequest_Requester");
            e.HasOne<tblUser>().WithMany().HasForeignKey(x=>x.ProcessedByUserId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_tblBookingRefundRequest_Processor");
            e.HasIndex(x=>new{x.BookingId,x.RequestedAtUtc}).HasDatabaseName("IX_tblBookingRefundRequest_Booking_Time");
            e.HasIndex(x=>new{x.Status,x.RequestedAtUtc}).HasDatabaseName("IX_tblBookingRefundRequest_Status_Time");
        });
        model.Entity<tblBookingEmailOutbox>(e=>{
            e.ToTable("tblBookingEmailOutbox","dbo",t=>{
                t.HasCheckConstraint("CK_tblBookingEmailOutbox_Event","EventType IN(1,2)");
                t.HasCheckConstraint("CK_tblBookingEmailOutbox_Status","Status IN(0,1,2,3,4,5)");
                t.HasCheckConstraint("CK_tblBookingEmailOutbox_Attempts","AttemptCount>=0");
                t.HasCheckConstraint("CK_tblBookingEmailOutbox_Sent","(Status=2 AND SentAtUtc IS NOT NULL) OR (Status<>2 AND SentAtUtc IS NULL)");
            });e.HasKey(x=>x.Id);e.Property(x=>x.Id).ValueGeneratedNever();
            e.HasAlternateKey(x=>new{x.BookingId,x.EventType}).HasName("UQ_tblBookingEmailOutbox_Event");
            e.Property(x=>x.Recipient).HasMaxLength(254);e.Property(x=>x.Subject).HasMaxLength(255);
            e.Property(x=>x.HtmlBody).HasColumnType("nvarchar(max)"); e.Property(x=>x.LastErrorCode).HasMaxLength(100);
            e.Property(x=>x.RowVersion).IsRowVersion();
            e.HasOne<tblBooking>().WithMany().HasForeignKey(x=>x.BookingId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("FK_tblBookingEmailOutbox_Booking");
            e.HasIndex(x=>new{x.Status,x.CreatedAtUtc}).HasDatabaseName("IX_tblBookingEmailOutbox_Status_Time");
        });
        // The approved SQL creates only these five secondary indexes. Do not imply
        // extra convention-generated FK indexes that are absent on the live schema.
        var allowed=new HashSet<string>{"IX_tblBookingConfirmation_Actor_Time","IX_tblBookingConfirmation_Table",
            "IX_tblBookingRefundRequest_Booking_Time","IX_tblBookingRefundRequest_Status_Time","IX_tblBookingEmailOutbox_Status_Time"};
        foreach(var type in new[]{typeof(tblBookingConfirmation),typeof(tblBookingRefundRequest),typeof(tblBookingEmailOutbox)})
        {
            var entity=model.Entity(type).Metadata;
            foreach(var index in entity.GetIndexes().Where(i=>!allowed.Contains(i.GetDatabaseName()??"")).ToArray())
                ((IConventionEntityType)entity).Builder.HasNoIndex((IConventionIndex)index,fromDataAnnotation:true);
        }
    }
}

