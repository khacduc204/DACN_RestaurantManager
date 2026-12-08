using System.Text;
using System.Text.Json;
using CommandLedgerChecks;
using KD_Restaurant.Services.CommandLedger;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

var checks = new (string Name, Func<Task> Run)[]
{
    ("01 new command", NewCommand),
    ("02 same-intent replay", Replay),
    ("03 replay after revoke", RevokedReplay),
    ("04 different payload", () => Conflict(first => LedgerFixture.Intent(first.Key, """{"increment":2}"""))),
    ("05 different target", () => Conflict(first => LedgerFixture.Intent(first.Key, target: 11))),
    ("06 different action", () => Conflict(first => LedgerFixture.Intent(first.Key, action: "fixture.other"))),
    ("07 canonical equivalence", () => Check(() =>
    {
        Equal(Digest("""{"b":{"x":1.00,"y":"a"},"a":[true,null,-0]}"""),
            Digest("""{"a":[true,null,0],"b":{"y":"\u0061","x":1e0}}"""));
        Throws<JsonException>(() => Digest("""{"a":1,"\u0061":2}"""));
    })),
    ("08 canonical distinction", () => Check(() =>
    {
        Different(Digest("""[9007199254740992,"1",null]"""), Digest("""[9007199254740993,"1",null]"""));
        Different(Digest("""[1,"1"]"""), Digest("""["1",1]"""));
        Different(Digest("""{"a":null}"""), Digest("""{}"""));
    })),
    ("09 typed target", ValidTarget),
    ("10 unknown target", () => RejectChange(() => new(new((AuditTargetType)99, 10), AuditField.TotalAmount, 0, 1))),
    ("11 forbidden field", () => RejectChange(() => new(new(AuditTargetType.Order, 10), AuditField.TargetUserId, 1, 2))),
    ("12 mutation and audit commit together", AtomicCommit),
    ("13 audit failure rolls back mutation", AuditFailure),
    ("14 mutation failure rolls back command", MutationFailure),
    ("15 lost commit reply and key resolution", LostReply),
    ("16 concurrency with same key", SameKey),
    ("17 concurrency with different keys", DifferentKeys),
    ("18 EF append-only tracked writes", EfAppendOnly),
    ("19 SQL Server model and DDL without connection", () => Check(SqlModel))
};

var failed = 0;
Console.WriteLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
foreach (var (name, run) in checks)
{
    try
    {
        await run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception error)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {name}: {error}");
    }
}
Console.WriteLine($"{checks.Length - failed}/{checks.Length} passed.");
return failed == 0 ? 0 : 1;

static async Task NewCommand()
{
    var store = new LedgerFixture();
    var intent = LedgerFixture.Intent();
    Equal(CommandStatus.NotStarted, (await store.Executor.ResolveAsync(intent)).Status);
    Equal((0, 0, 0L), store.Snapshot());
    var outcome = await store.Execute(intent);
    Equal(CommandStatus.Committed, outcome.Status);
    Equal<DurableResult?>(new(10, 1), outcome.Result);
    Equal((1, 1, 1L), store.Snapshot());
    var row = store.Entry(intent.Key);
    Equal(intent.CorrelationId, row.CorrelationId);
    Equal(intent.PayloadDigest, row.PayloadDigest);
    Equal(3L, row.AuthorityRevision);
}

static async Task Replay()
{
    var store = new LedgerFixture();
    var intent = LedgerFixture.Intent();
    var committed = await store.Execute(intent);
    var replay = await store.Execute(LedgerFixture.Intent(intent.Key, """{ "increment": 1.0 }"""));
    Equal(CommandStatus.Replayed, replay.Status);
    Equal(committed.Result, replay.Result);
    Equal((1, 1, 1L), store.Snapshot());
    Equal(1, store.MutationCalls);
    Equal(intent.CorrelationId, store.Entry(intent.Key).CorrelationId);
}

static async Task RevokedReplay()
{
    var store = new LedgerFixture();
    var intent = LedgerFixture.Intent();
    Equal(CommandStatus.Committed, (await store.Execute(intent)).Status);
    store.Authorized = false;
    foreach (var response in new[] { await store.Execute(intent), await store.Executor.ResolveAsync(intent) })
    {
        Equal(CommandStatus.Forbidden, response.Status);
        Equal<DurableResult?>(null, response.Result);
    }
    Equal((1, 1, 1L), store.Snapshot());
    Equal(1, store.MutationCalls);
}

static async Task Conflict(Func<CommandIntent, CommandIntent> alter)
{
    var store = new LedgerFixture();
    var intent = LedgerFixture.Intent();
    Equal(CommandStatus.Committed, (await store.Execute(intent)).Status);
    var conflicting = alter(intent);
    var result = await store.Execute(conflicting);
    Equal(CommandStatus.Conflict, result.Status);
    Equal<DurableResult?>(null, result.Result);
    Equal((1, 1, 1L), store.Snapshot());
    Equal(1, store.MutationCalls);
    if (conflicting.Target != intent.Target)
        Equal(0L, store.Snapshot(conflicting.Target.Id).Value);
}

static async Task ValidTarget()
{
    var store = new LedgerFixture();
    var intent = LedgerFixture.Intent();
    Equal(CommandStatus.Committed, (await store.Execute(intent)).Status);
    var child = store.Entry(intent.Key).Changes.Single();
    Equal((AuditTargetType.Order, 10L, AuditField.TotalAmount, (long?)0, (long?)1),
        (child.TargetType, child.TargetId, child.Field, child.Before, child.After));
    Equal(intent.CorrelationId, child.CorrelationId);
}

static async Task RejectChange(Func<TypedChange> invalidChange)
{
    var store = new LedgerFixture();
    var intent = LedgerFixture.Intent();
    var response = await store.Executor.ExecuteAsync(intent, (transaction, _) =>
    {
        var mutation = transaction.Increment(intent.Target.Id);
        return ValueTask.FromResult(mutation with { Changes = [invalidChange()] });
    });
    Equal(CommandStatus.RolledBack, response.Status);
    Equal(typeof(ArgumentException), response.Failure?.GetType());
    Equal((0, 0, 0L), store.Snapshot());
}

static async Task AtomicCommit()
{
    var store = new LedgerFixture();
    var intent = LedgerFixture.Intent();
    var result = await store.Executor.ExecuteAsync(intent, (transaction, _) =>
    {
        var mutation = transaction.Increment(intent.Target.Id);
        Equal((0, 0, 0L), store.Snapshot());
        return ValueTask.FromResult(mutation);
    });
    Equal(CommandStatus.Committed, result.Status);
    Equal((1, 1, 1L), store.Snapshot());
    Equal(1L, store.Entry(intent.Key).ResultVersion);
}

static async Task AuditFailure()
{
    var store = new LedgerFixture { FailSave = true };
    var intent = LedgerFixture.Intent();
    Equal(CommandStatus.RolledBack, (await store.Execute(intent)).Status);
    Equal((0, 0, 0L), store.Snapshot());
    Equal(CommandStatus.NotStarted, (await store.Executor.ResolveAsync(intent)).Status);
    store.FailSave = false;
    Equal(CommandStatus.Committed, (await store.Execute(intent)).Status);
    Equal((1, 1, 1L), store.Snapshot());
}

static async Task MutationFailure()
{
    var store = new LedgerFixture();
    var intent = LedgerFixture.Intent();
    var result = await store.Executor.ExecuteAsync(intent, (transaction, _) =>
    {
        transaction.Increment(intent.Target.Id);
        throw new InvalidOperationException("Fixture mutation failed after staging a write.");
    });
    Equal(CommandStatus.RolledBack, result.Status);
    Equal<DurableResult?>(null, result.Result);
    Equal((0, 0, 0L), store.Snapshot());
    Equal(CommandStatus.NotStarted, (await store.Executor.ResolveAsync(intent)).Status);
}

static async Task LostReply()
{
    var store = new LedgerFixture { LoseCommitReply = true };
    var intent = LedgerFixture.Intent();
    var response = await store.Execute(intent);
    Equal(CommandStatus.CommitUnknown, response.Status);
    Equal<DurableResult?>(null, response.Result);
    Equal((1, 1, 1L), store.Snapshot());
    var resolved = await store.Executor.ResolveAsync(intent);
    Equal(CommandStatus.Replayed, resolved.Status);
    Equal<DurableResult?>(new(10, 1), resolved.Result);
    Equal(CommandStatus.Replayed, (await store.Execute(intent)).Status);
    Equal((1, 1, 1L), store.Snapshot());
    Equal(1, store.MutationCalls);
}

static async Task SameKey()
{
    var store = new LedgerFixture();
    var intent = LedgerFixture.Intent();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var first = store.Executor.ExecuteAsync(intent, async (transaction, token) =>
    {
        var pending = transaction.Increment(intent.Target.Id);
        entered.TrySetResult();
        await release.Task.WaitAsync(token);
        return pending;
    }, timeout.Token);
    await entered.Task.WaitAsync(timeout.Token);
    var second = store.Execute(intent);
    await store.Contended.Task.WaitAsync(timeout.Token);
    Equal(false, second.IsCompleted);
    Equal((0, 0, 0L), store.Snapshot());
    release.SetResult();
    var responses = await Task.WhenAll(first, second).WaitAsync(timeout.Token);
    Equal(CommandStatus.Committed, responses[0].Status);
    Equal(CommandStatus.Replayed, responses[1].Status);
    Equal(responses[0].Result, responses[1].Result);
    Equal((1, 1, 1L), store.Snapshot());
    Equal(1, store.MutationCalls);
}

static async Task DifferentKeys()
{
    var store = new LedgerFixture();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var bothEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var entered = 0;
    Task<CommandOutcome> Run(CommandIntent intent) =>
        store.Executor.ExecuteAsync(intent, async (transaction, token) =>
        {
            var pending = transaction.Increment(intent.Target.Id);
            if (Interlocked.Increment(ref entered) == 2) bothEntered.TrySetResult();
            await release.Task.WaitAsync(token);
            return pending;
        }, timeout.Token);
    var first = Run(LedgerFixture.Intent(target: 10));
    var second = Run(LedgerFixture.Intent(target: 11));
    await bothEntered.Task.WaitAsync(timeout.Token);
    Equal((0, 0, 0L), store.Snapshot());
    release.SetResult();
    var outcomes = await Task.WhenAll(first, second).WaitAsync(timeout.Token);
    foreach (var outcome in outcomes) Equal(CommandStatus.Committed, outcome.Status);
    Equal((2, 2, 1L), store.Snapshot(10));
    Equal((2, 2, 1L), store.Snapshot(11));
    Equal(2, store.MutationCalls);
}

static CommandLedgerDbContext ModelContext() =>
    new(new DbContextOptionsBuilder<CommandLedgerDbContext>().UseSqlServer().Options);

static async Task EfAppendOnly()
{
    var source = new LedgerFixture();
    var intent = LedgerFixture.Intent();
    await source.Execute(intent);
    foreach (var type in new[] { typeof(CommandLedgerEntry), typeof(CommandAuditChange) })
    foreach (var state in new[] { EntityState.Modified, EntityState.Deleted })
    {
        await using var db = ModelContext();
        // Defer EF's NO ACTION relationship check so this also exercises our
        // SaveChanges guard when the caller stages a parent deletion.
        db.ChangeTracker.CascadeDeleteTiming = CascadeTiming.OnSaveChanges;
        var row = source.Entry(intent.Key);
        // Assign fixtures' database keys before tracking to simulate loaded rows.
        var parent = db.Entry(row);
        parent.Property(r => r.Id).CurrentValue = 1;
        var child = db.Entry(row.Changes.Single());
        child.Property(r => r.CommandLedgerEntryId).CurrentValue = 1;
        parent.State = EntityState.Unchanged;
        child.State = EntityState.Unchanged;
        db.Entry(type == typeof(CommandLedgerEntry) ? (object)row : child.Entity).State = state;
        var sync = Throws<InvalidOperationException>(() => db.SaveChanges());
        Equal("Command ledger and typed audit are append-only.", sync.Message);
        try
        {
            await db.SaveChangesAsync();
            throw new Exception("Expected EF append-only protection.");
        }
        catch (InvalidOperationException error) { Equal(sync.Message, error.Message); }
        Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
    }
    await using var appendAttempt = ModelContext();
    appendAttempt.Entry(source.Entry(intent.Key).Changes.Single()).State = EntityState.Added;
    var orphan = Throws<InvalidOperationException>(() => appendAttempt.SaveChanges());
    Equal("Typed audit can only be appended with a new command.", orphan.Message);
    Equal(System.Data.ConnectionState.Closed, appendAttempt.Database.GetDbConnection().State);
    Equal((1, 1, 1L), source.Snapshot());
}

static void SqlModel()
{
    using var db = ModelContext();
    var model = db.GetService<IDesignTimeModel>().Model;
    var entries = model.FindEntityType(typeof(CommandLedgerEntry))!;
    var businessIndex = entries.GetIndexes().Single(index => index.IsUnique);
    Equal("Environment,BusinessNamespace,CommandId", string.Join(",", businessIndex.Properties.Select(p => p.Name)));
    Equal("Latin1_General_100_BIN2", entries.FindProperty(nameof(CommandLedgerEntry.Environment))!.GetCollation());
    Equal("Latin1_General_100_BIN2", entries.FindProperty(nameof(CommandLedgerEntry.BusinessNamespace))!.GetCollation());
    var child = model.FindEntityType(typeof(CommandAuditChange))!;
    Equal(DeleteBehavior.NoAction, child.GetForeignKeys().Single().DeleteBehavior);
    Equal("CommandLedgerEntryId,Sequence", string.Join(",", child.FindPrimaryKey()!.Properties.Select(p => p.Name)));
    var sql = db.Database.GenerateCreateScript();
    if (!sql.Contains("CREATE UNIQUE INDEX", StringComparison.Ordinal) ||
        !sql.Contains("([Environment], [BusinessNamespace], [CommandId])", StringComparison.Ordinal))
        throw new Exception("Generated SQL is missing the composite unique index.");
    Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
}

static string Digest(string json) => CanonicalPayload.Digest(Encoding.UTF8.GetBytes(json));
static Task Check(Action assertion) { assertion(); return Task.CompletedTask; }
static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected {expected}, got {actual}.");
}
static void Different<T>(T left, T right)
{
    if (EqualityComparer<T>.Default.Equals(left, right))
        throw new Exception($"Expected distinct values, got {left} twice.");
}
static T Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T error) { return error; }
    throw new Exception($"Expected {typeof(T).Name}.");
}
