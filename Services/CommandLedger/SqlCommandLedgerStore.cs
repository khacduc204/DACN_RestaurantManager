using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KD_Restaurant.Services.CommandLedger;

public sealed class SqlCommandLedgerStore<TContext>(IDbContextFactory<TContext> factory)
    : ICommandLedgerStore<TContext> where TContext : CommandLedgerDbContext
{
    public async ValueTask<ICommandLedgerTransaction<TContext>> BeginAsync(CommandKey key, CancellationToken token)
    {
        var context = await factory.CreateDbContextAsync(token);
        try
        {
            if (!context.Database.IsSqlServer())
                throw new InvalidOperationException("This command ledger adapter requires SQL Server.");
            var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
            try
            {
                // Lowercase ASCII identifiers exclude the separator and always produce
                // the same resource for the same validated composite key.
                var identity = Encoding.ASCII.GetBytes($"{key.Environment}/{key.BusinessNamespace}/{key.CommandId:N}");
                var resource = "KD.CommandLedger." + Convert.ToHexString(SHA256.HashData(identity));
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    DECLARE @lockResult int;
                    EXEC @lockResult = sys.sp_getapplock
                        @Resource = {resource}, @LockMode = 'Exclusive',
                        @LockOwner = 'Transaction', @LockTimeout = 10000;
                    IF @lockResult < 0
                        THROW 51001, 'Command key lock could not be acquired.', 1;
                    """, token);
                return new LedgerTransaction(context, transaction, key);
            }
            catch
            {
                await transaction.DisposeAsync();
                throw;
            }
        }
        catch
        {
            await context.DisposeAsync();
            throw;
        }
    }

    private sealed class LedgerTransaction(TContext context, IDbContextTransaction transaction, CommandKey key)
        : ICommandLedgerTransaction<TContext>
    {
        public TContext Unit => context;

        public async ValueTask<CommandLedgerEntry?> FindAsync(CancellationToken token) =>
            await context.CommandEntries.AsNoTracking().SingleOrDefaultAsync(
                row => row.Environment == key.Environment &&
                       row.BusinessNamespace == key.BusinessNamespace &&
                       row.CommandId == key.CommandId, token);

        public async ValueTask SaveAsync(CommandLedgerEntry entry, CancellationToken token)
        {
            context.CommandEntries.Add(entry);
            await context.SaveChangesAsync(token);
        }

        public async ValueTask RollbackAsync(CancellationToken token) =>
            await transaction.RollbackAsync(token);

        public async ValueTask CommitAsync(CancellationToken token) =>
            await transaction.CommitAsync(token);

        public async ValueTask DisposeAsync()
        {
            try { await transaction.DisposeAsync(); }
            finally { await context.DisposeAsync(); }
        }
    }
}

