using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services.CommandLedger;

// Standalone EF model for C1. A future caller can derive a context that maps
// both its mutation and these tables on the same connection and transaction.
public class CommandLedgerDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<CommandLedgerEntry> CommandEntries => Set<CommandLedgerEntry>();
    public DbSet<CommandAuditChange> CommandChanges => Set<CommandAuditChange>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<CommandLedgerEntry>(entity =>
        {
            entity.ToTable("CommandLedgerEntry");
            entity.HasKey(row => row.Id);
            entity.HasIndex(row => new { row.Environment, row.BusinessNamespace, row.CommandId }).IsUnique();
            entity.HasIndex(row => row.CorrelationId);
            entity.Property(row => row.Environment).HasMaxLength(32).IsUnicode(false).IsRequired()
                .UseCollation("Latin1_General_100_BIN2");
            entity.Property(row => row.BusinessNamespace).HasMaxLength(64).IsUnicode(false).IsRequired()
                .UseCollation("Latin1_General_100_BIN2");
            entity.Property(row => row.Action).HasMaxLength(64).IsUnicode(false).IsRequired();
            entity.Property(row => row.Step).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(row => row.PayloadDigest).HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
            entity.HasMany(row => row.Changes).WithOne().HasForeignKey(row => row.CommandLedgerEntryId)
                .OnDelete(DeleteBehavior.NoAction);
            entity.Navigation(row => row.Changes).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
        modelBuilder.Entity<CommandAuditChange>(entity =>
        {
            entity.ToTable("CommandAuditChange");
            entity.HasKey(row => new { row.CommandLedgerEntryId, row.Sequence });
            entity.HasIndex(row => new { row.TargetType, row.TargetId });
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        CheckAppendOnly();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        CheckAppendOnly();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void CheckAppendOnly()
    {
        // Detect explicitly even when the caller disables automatic detection.
        ChangeTracker.DetectChanges();
        var trackedEntries = ChangeTracker.Entries().ToArray();
        var newChildren = trackedEntries
            .Where(entry => entry.State == EntityState.Added)
            .Select(entry => entry.Entity)
            .OfType<CommandLedgerEntry>()
            .SelectMany(entry => entry.Changes)
            .ToHashSet();
        foreach (var tracked in trackedEntries)
        {
            if (tracked.Entity is not (CommandLedgerEntry or CommandAuditChange)) continue;
            if (tracked.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Command ledger and typed audit are append-only.");
            if (tracked is { State: EntityState.Added, Entity: CommandAuditChange child } && !newChildren.Contains(child))
                throw new InvalidOperationException("Typed audit can only be appended with a new command.");
        }
    }
}

