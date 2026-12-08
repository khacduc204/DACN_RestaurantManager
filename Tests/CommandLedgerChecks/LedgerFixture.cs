using System.Collections.Concurrent;
using System.Text;
using KD_Restaurant.Services.CommandLedger;

namespace CommandLedgerChecks;

internal sealed class LedgerFixture : ICommandLedgerStore<LedgerFixture.Transaction>
{
    private readonly ConcurrentDictionary<CommandKey, SemaphoreSlim> _gates = new();
    private readonly object _sync = new();
    private readonly Dictionary<CommandKey, CommandLedgerEntry> _entries = new();
    private readonly Dictionary<long, long> _values = new();
    private int _calls;

    internal bool Authorized { get; set; } = true;
    internal bool FailSave { get; set; }
    internal bool LoseCommitReply { get; set; }
    internal int MutationCalls => Volatile.Read(ref _calls);
    internal TaskCompletionSource Contended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal CommandLedgerExecutor<Transaction> Executor =>
        new(this, (_, _, _) => ValueTask.FromResult<long?>(Authorized ? 3L : null), TimeProvider.System);

    internal static CommandIntent Intent(CommandKey? key = null, string payload = """{"increment":1}""",
        long target = 10, string action = "fixture.increment") =>
        new(key ?? new("test", "fixture", Guid.NewGuid()), action, new(LedgerActorKind.Service, 12),
            new(AuditTargetType.Order, target), Encoding.UTF8.GetBytes(payload), Guid.NewGuid());

    internal Task<CommandOutcome> Execute(CommandIntent intent) =>
        Executor.ExecuteAsync(intent, (transaction, _) => ValueTask.FromResult(transaction.Increment(intent.Target.Id)));

    internal (int Entries, int Changes, long Value) Snapshot(long target = 10)
    {
        lock (_sync)
            return (_entries.Count, _entries.Values.Sum(row => row.Changes.Count), _values.GetValueOrDefault(target));
    }

    internal CommandLedgerEntry Entry(CommandKey key)
    {
        lock (_sync) return _entries[key];
    }

    public async ValueTask<ICommandLedgerTransaction<Transaction>> BeginAsync(CommandKey key, CancellationToken token)
    {
        var gate = _gates.GetOrAdd(key, _ => new(1));
        if (!gate.Wait(0))
        {
            Contended.TrySetResult();
            await gate.WaitAsync(token);
        }
        return new Transaction(this, gate, key);
    }

    internal sealed class Transaction(LedgerFixture store, SemaphoreSlim gate, CommandKey key)
        : ICommandLedgerTransaction<Transaction>
    {
        private (long Target, long Value)? _pendingValue;
        private CommandLedgerEntry? _pendingEntry;

        public Transaction Unit => this;

        internal CommandMutation Increment(long target)
        {
            Interlocked.Increment(ref store._calls);
            var before = store.Snapshot(target).Value;
            _pendingValue = (target, before + 1);
            return new(new(target, before + 1), [new(new(AuditTargetType.Order, target),
                AuditField.TotalAmount, before, before + 1)]);
        }

        public ValueTask<CommandLedgerEntry?> FindAsync(CancellationToken token)
        {
            lock (store._sync) return ValueTask.FromResult(store._entries.GetValueOrDefault(key));
        }

        public ValueTask SaveAsync(CommandLedgerEntry entry, CancellationToken token)
        {
            _pendingEntry = entry;
            if (store.FailSave) throw new InvalidOperationException("Fixture audit write failed.");
            return ValueTask.CompletedTask;
        }

        public ValueTask CommitAsync(CancellationToken token)
        {
            var value = _pendingValue ?? throw new InvalidOperationException("Fixture mutation is missing.");
            lock (store._sync)
            {
                store._entries.Add(key, _pendingEntry ?? throw new InvalidOperationException("Fixture audit is missing."));
                store._values[value.Target] = value.Value;
            }
            if (store.LoseCommitReply) throw new TimeoutException("Fixture lost the commit response.");
            return ValueTask.CompletedTask;
        }

        public ValueTask RollbackAsync(CancellationToken token)
        {
            _pendingValue = null;
            _pendingEntry = null;
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            gate.Release();
            return ValueTask.CompletedTask;
        }
    }
}
