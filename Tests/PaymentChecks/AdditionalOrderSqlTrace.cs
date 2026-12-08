using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Diagnostics;

internal sealed class AdditionalOrderSqlTrace(string name, Func<Task>? afterFirstCommit = null,
    Func<Task>? beforeCommit = null, bool captureSqlIdentity = false) : DbTransactionInterceptor
{
    internal sealed record Stamp(long Ticks, DateTimeOffset Utc)
    {
        public static Stamp Now() => new(Stopwatch.GetTimestamp(), DateTimeOffset.UtcNow);
    }

    internal sealed record TransactionIdentity(int Spid, Guid ClientConnectionId, Guid EfConnectionId,
        Guid EfTransactionId, Guid ContextId, long SqlTransactionId, string Isolation);

    internal sealed record CommitEvidence(TransactionIdentity Identity, Stamp Before, Stamp After);
    internal sealed record SaveEvidence(Guid TransactionId, Stamp Saved);

    public ISaveChangesInterceptor Saves => new SaveTrace(this, name);
    public int Commits { get; private set; }
    public int Spid { get; private set; }
    public TransactionIdentity? Current { get; private set; }
    public TransactionIdentity? FirstTransaction { get; private set; }
    public CommitEvidence? FirstCommit { get; private set; }
    public SaveEvidence? FirstSave { get; private set; }
    private Stamp? committing;

    public override async ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData data,
        DbTransaction result, CancellationToken cancellationToken = default)
    {
        var sql = (SqlConnection)connection;
        Spid = sql.ServerProcessId;
        if (captureSqlIdentity)
        {
            await using var command = sql.CreateCommand();
            command.Transaction = (SqlTransaction)result;
            command.CommandTimeout = 5;
            command.CommandText = "SELECT CURRENT_TRANSACTION_ID()";
            var sqlTransactionId = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
            if (sqlTransactionId <= 0 || data.Context == null)
                throw new InvalidOperationException("Missing writer transaction identity.");
            Current = new(Spid, sql.ClientConnectionId, data.ConnectionId, data.TransactionId,
                data.Context.ContextId.InstanceId, sqlTransactionId, result.IsolationLevel.ToString());
            FirstTransaction ??= Current;
        }
        Trace("begin", data, result.IsolationLevel.ToString());
        return result;
    }

    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
        TransactionEventData data, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (beforeCommit != null) await beforeCommit();
        committing = Stamp.Now();
        return result;
    }

    public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData data,
        CancellationToken cancellationToken = default)
    {
        var committed = Stamp.Now();
        var first = ++Commits == 1;
        if (first)
        {
            if (Current is { } identity && committing is { } started && identity.EfTransactionId == data.TransactionId)
                FirstCommit = new(identity, started, committed);
        }
        Trace("commit", data, stamp: committed);
        if (first && afterFirstCommit != null) await afterFirstCommit();
    }

    public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData data,
        CancellationToken cancellationToken = default)
    {
        Trace("rollback", data);
        return Task.CompletedTask;
    }

    public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData data,
        CancellationToken cancellationToken = default)
    {
        Trace("transaction-error", data);
        ReportError(name, data.Exception);
        return Task.CompletedTask;
    }

    private void Trace(string phase, TransactionEventData data, string? isolation = null, Stamp? stamp = null)
    {
        stamp ??= Stamp.Now();
        Write(new { name, phase, utc = stamp.Utc, stamp, Spid, data.TransactionId,
            data.ConnectionId, identity = Current, isolation });
    }

    public static void Write(object value) => Console.WriteLine(JsonSerializer.Serialize(value));

    private sealed class SaveTrace(AdditionalOrderSqlTrace trace, string name) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Write(new { name, phase = "saving", utc = DateTimeOffset.UtcNow,
                transactionId = data.Context?.Database.CurrentTransaction?.TransactionId });
            return ValueTask.FromResult(result);
        }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result,
            CancellationToken cancellationToken = default)
        {
            var stamp = Stamp.Now();
            var transactionId = data.Context?.Database.CurrentTransaction?.TransactionId;
            if (transactionId is { } id && result > 0) trace.FirstSave ??= new(id, stamp);
            Write(new { name, phase = "saved-before-commit", utc = stamp.Utc, stamp, rows = result,
                transactionId, identity = trace.Current });
            return ValueTask.FromResult(result);
        }
    }

    public static void ReportError(string name, Exception error)
    {
        for (Exception? current = error; current != null; current = current.InnerException)
        {
            if (current is SqlException sql)
                foreach (SqlError detail in sql.Errors)
                    Write(new { name, kind = detail.Number switch {
                        1205 => "deadlock", 1222 => "lock-timeout", -2 => "client-timeout",
                        547 => "check-or-fk", 2601 or 2627 => "unique", _ => "sql-error"
                    }, detail.Number, detail.State, detail.Message });
            else
                Write(new { name, kind = current is TimeoutException or OperationCanceledException ? "client-timeout" : "exception",
                    type = current.GetType().Name, current.Message });
        }
    }
}
