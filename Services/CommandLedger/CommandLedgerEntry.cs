namespace KD_Restaurant.Services.CommandLedger;

public sealed class CommandLedgerEntry
{
    private readonly List<CommandAuditChange> _changes = new();

    public long Id { get; private set; }
    public string Environment { get; private set; } = null!;
    public string BusinessNamespace { get; private set; } = null!;
    public Guid CommandId { get; private set; }
    public string Action { get; private set; } = null!;
    public LedgerActorKind ActorKind { get; private set; }
    public long ActorId { get; private set; }
    public long AuthorityRevision { get; private set; }
    public AuditTargetType TargetType { get; private set; }
    public long TargetId { get; private set; }
    public short PayloadVersion { get; private set; }
    public string PayloadDigest { get; private set; } = null!;
    public Guid CorrelationId { get; private set; }
    public string Step { get; private set; } = null!;
    public long ResultTargetId { get; private set; }
    public long ResultVersion { get; private set; }
    public DateTimeOffset RecordedAtUtc { get; private set; }
    public IReadOnlyList<CommandAuditChange> Changes => _changes.AsReadOnly();

    private CommandLedgerEntry() { }

    public static CommandLedgerEntry Create(CommandIntent intent, long authorityRevision,
        CommandMutation mutation, DateTimeOffset recordedAtUtc)
    {
        if (authorityRevision < 0 || mutation.Result.TargetId <= 0 || mutation.Result.Version < 0)
            throw new ArgumentException("Invalid authority revision or durable result.");
        if (mutation.Changes.Count is < 1 or > 256)
            throw new ArgumentException("A mutation must have between 1 and 256 typed changes.");

        var entry = new CommandLedgerEntry
        {
            Environment = intent.Key.Environment,
            BusinessNamespace = intent.Key.BusinessNamespace,
            CommandId = intent.Key.CommandId,
            Action = intent.Action,
            ActorKind = intent.Actor.Kind,
            ActorId = intent.Actor.Id,
            AuthorityRevision = authorityRevision,
            TargetType = intent.Target.Type,
            TargetId = intent.Target.Id,
            PayloadVersion = CanonicalPayload.Version,
            PayloadDigest = intent.PayloadDigest,
            CorrelationId = intent.CorrelationId,
            Step = intent.Step,
            ResultTargetId = mutation.Result.TargetId,
            ResultVersion = mutation.Result.Version,
            RecordedAtUtc = recordedAtUtc.ToUniversalTime()
        };
        foreach (var change in mutation.Changes)
            entry._changes.Add(new CommandAuditChange(entry.CorrelationId, entry._changes.Count + 1, change));
        return entry;
    }

    internal bool Matches(CommandIntent intent) =>
        ActorKind == intent.Actor.Kind && ActorId == intent.Actor.Id &&
        TargetType == intent.Target.Type && TargetId == intent.Target.Id &&
        Action == intent.Action && Step == intent.Step && PayloadVersion == CanonicalPayload.Version &&
        PayloadDigest == intent.PayloadDigest;

    internal DurableResult GetResult() => new(ResultTargetId, ResultVersion);
}

public sealed class CommandAuditChange
{
    public long CommandLedgerEntryId { get; private set; }
    public int Sequence { get; private set; }
    public Guid CorrelationId { get; private set; }
    public AuditTargetType TargetType { get; private set; }
    public long TargetId { get; private set; }
    public AuditField Field { get; private set; }
    public long? Before { get; private set; }
    public long? After { get; private set; }

    private CommandAuditChange() { }

    internal CommandAuditChange(Guid correlationId, int sequence, TypedChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Sequence = sequence;
        CorrelationId = correlationId;
        TargetType = change.Target.Type;
        TargetId = change.Target.Id;
        Field = change.Field;
        Before = change.Before;
        After = change.After;
    }
}

