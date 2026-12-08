namespace KD_Restaurant.Services.CommandLedger;

public sealed class CommandLedgerExecutor<TUnit>(ICommandLedgerStore<TUnit> store,
    CheckCommandAuthority<TUnit> authorize, TimeProvider clock)
{
    public Task<CommandOutcome> ExecuteAsync(CommandIntent intent,
        Func<TUnit, CancellationToken, ValueTask<CommandMutation>> mutate, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        return RunAsync(intent, mutate, token);
    }

    // Reconcile using the original key and intent. A missing committed row permits
    // a retry with that key after the key gate has been acquired.
    public Task<CommandOutcome> ResolveAsync(CommandIntent intent, CancellationToken token = default) =>
        RunAsync(intent, null, token);

    private async Task<CommandOutcome> RunAsync(CommandIntent intent,
        Func<TUnit, CancellationToken, ValueTask<CommandMutation>>? mutate, CancellationToken token)
    {
        var transaction = await store.BeginAsync(intent.Key, token);
        CommandOutcome outcome;
        try
        {
            outcome = await RunInTransactionAsync(transaction, intent, mutate, token);
        }
        catch (Exception error)
        {
            try { await transaction.DisposeAsync(); }
            catch (Exception cleanupError) { throw new AggregateException(error, cleanupError); }
            throw;
        }

        try { await transaction.DisposeAsync(); }
        catch (Exception cleanupError)
        {
            // Preserve the transaction outcome. Failure is for internal diagnostics.
            return outcome with { Failure = outcome.Failure == null
                ? cleanupError : new AggregateException(outcome.Failure, cleanupError) };
        }
        return outcome;
    }

    private async Task<CommandOutcome> RunInTransactionAsync(ICommandLedgerTransaction<TUnit> transaction,
        CommandIntent intent, Func<TUnit, CancellationToken, ValueTask<CommandMutation>>? mutate,
        CancellationToken token)
    {
        var revision = await authorize(transaction.Unit, intent, token);
        if (!revision.HasValue) return new(CommandStatus.Forbidden);

        var existing = await transaction.FindAsync(token);
        if (existing != null)
            return existing.Matches(intent)
                ? new(CommandStatus.Replayed, existing.GetResult())
                : new(CommandStatus.Conflict);

        if (mutate == null) return new(CommandStatus.NotStarted);
        CommandMutation mutation;
        try
        {
            mutation = await mutate(transaction.Unit, token);
            var entry = CommandLedgerEntry.Create(intent, revision.Value, mutation, clock.GetUtcNow());
            await transaction.SaveAsync(entry, token);
        }
        catch (Exception error)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
                return new(CommandStatus.RolledBack, Failure: error);
            }
            catch (Exception rollbackError)
            {
                return new(CommandStatus.CommitUnknown, Failure: new AggregateException(error, rollbackError));
            }
        }

        try
        {
            await transaction.CommitAsync(token);
            return new(CommandStatus.Committed, mutation.Result);
        }
        catch (Exception error)
        {
            // A failed commit response cannot distinguish rollback from a committed write.
            return new(CommandStatus.CommitUnknown, Failure: error);
        }
    }
}
