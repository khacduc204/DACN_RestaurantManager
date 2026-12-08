using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using static MembershipSqlHarness;

internal sealed class MembershipSqlTrace(string run, string writer, bool holdCard, bool pauseFirstCommit = false)
{
    private int sequence;
    private bool HoldCard { get; } = holdCard;
    private bool PauseFirstCommit { get; } = pauseFirstCommit;
    private readonly HashSet<Guid> openTransactions = [];
    public int Spid { get; set; }
    public int CommitCount { get; private set; }
    public bool HadSqlFailure { get; private set; }
    public TaskCompletionSource CardHeld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ReleaseCard { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ReceiptCommitted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ContinueAfterReceipt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public DbCommandInterceptor Commands => new CommandTrace(this);
    public DbTransactionInterceptor Transactions => new TransactionTrace(this);

    private void Command(DbCommand command, CommandEventData data) =>
        Log("command", new { run, writer, Spid, sequence = ++sequence, data.CommandId, sql = command.CommandText });

    private void Transaction(string phase, Guid id, string? isolation = null) =>
        Log("transaction", new { run, writer, Spid, sequence = ++sequence, transactionId = id, phase, isolation });

    public void ReportUncommittedTransactions()
    {
        foreach (var id in openTransactions)
            Transaction("writer-ended-without-observed-commit-or-explicit-rollback", id);
    }

    private sealed class CommandTrace(MembershipSqlTrace trace) : DbCommandInterceptor
    {
        private DbTransaction? cardTransaction;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Record(command, eventData);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command, eventData);
            return ValueTask.FromResult(result);
        }

        private void Record(DbCommand command, CommandEventData eventData)
        {
            trace.Command(command, eventData);
            if (command.CommandText.Contains("[tblPointHistory]", StringComparison.Ordinal) &&
                (cardTransaction == null || !ReferenceEquals(cardTransaction, command.Transaction)))
            {
                Log("assertion-failed", new { trace.Spid, eventData.CommandId, assertion = "card-lock-before-history" });
                throw new InvalidOperationException("PointHistory was accessed before the card lock in this transaction.");
            }
        }

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM [tblMembershipCard] WITH (UPDLOCK, HOLDLOCK)", StringComparison.Ordinal))
            {
                cardTransaction = command.Transaction;
                Log("card-lock-statement-completed", new { trace.Spid, eventData.CommandId });
                if (trace.CardHeld.TrySetResult() && trace.HoldCard)
                    await trace.ReleaseCard.Task.WaitAsync(MembershipSqlCases.Deadline, cancellationToken);
            }
            return result;
        }

        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            trace.HadSqlFailure = true;
            Log("command-failed", new { trace.Spid, eventData.CommandId, sqlErrors = SqlErrors(eventData.Exception) });
            return Task.CompletedTask;
        }
    }

    private sealed class TransactionTrace(MembershipSqlTrace trace) : DbTransactionInterceptor
    {
        public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection,
            TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            trace.openTransactions.Add(eventData.TransactionId);
            trace.Transaction("started", eventData.TransactionId, result.IsolationLevel.ToString());
            if (result.IsolationLevel != IsolationLevel.Serializable)
                throw new InvalidOperationException("Expected Serializable transaction.");
            return ValueTask.FromResult(result);
        }

        public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            trace.openTransactions.Remove(eventData.TransactionId);
            trace.Transaction("committed", eventData.TransactionId);
            if (++trace.CommitCount == 1 && trace.PauseFirstCommit)
            {
                trace.ReceiptCommitted.TrySetResult();
                await trace.ContinueAfterReceipt.Task.WaitAsync(MembershipSqlCases.Deadline, cancellationToken);
            }
        }

        public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            trace.openTransactions.Remove(eventData.TransactionId);
            trace.Transaction("rolled-back", eventData.TransactionId);
            return Task.CompletedTask;
        }

        public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            trace.HadSqlFailure = true;
            Log("transaction-failed", new { trace.Spid, eventData.TransactionId, sqlErrors = SqlErrors(eventData.Exception) });
            return Task.CompletedTask;
        }
    }
}
