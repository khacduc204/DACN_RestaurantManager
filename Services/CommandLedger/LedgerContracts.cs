using System.Text.RegularExpressions;

namespace KD_Restaurant.Services.CommandLedger;

public sealed record CommandKey
{
    public string Environment { get; }
    public string BusinessNamespace { get; }
    public Guid CommandId { get; }

    public CommandKey(string environment, string businessNamespace, Guid commandId)
    {
        Environment = LedgerIdentifier.Require(environment, 32);
        BusinessNamespace = LedgerIdentifier.Require(businessNamespace, 64);
        CommandId = commandId != Guid.Empty ? commandId : throw new ArgumentException("Command ID is required.");
    }
}

internal static class LedgerIdentifier
{
    internal static string Require(string value, int limit)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > limit || !Regex.IsMatch(value, @"\A[a-z0-9][a-z0-9._-]*\z", RegexOptions.CultureInvariant))
            throw new ArgumentException("Expected a bounded lowercase service identifier.");
        return value;
    }
}

public enum AuditTargetType
{
    Booking = 1, Order, OrderDetail, Payment, Receipt, Card, BranchAssignment, GlobalPolicy
}

public readonly record struct AuditTarget(AuditTargetType Type, long Id)
{
    internal void Validate()
    {
        if (!Enum.IsDefined(Type) || Id <= 0) throw new ArgumentException("Invalid audit target.");
    }
}

public enum AuditField
{
    Status = 1, TableId, BranchId, FinancialState, TotalAmount, Quantity, UnitPrice,
    OriginalPrice, Amount, PaymentState, ReceiptReferenceId, Points, IsActive,
    TargetUserId, PolicyRevision, EligibilityEpoch
}

public sealed record TypedChange
{
    public AuditTarget Target { get; }
    public AuditField Field { get; }
    public long? Before { get; }
    public long? After { get; }

    public TypedChange(AuditTarget target, AuditField field, long? before, long? after)
    {
        target.Validate();
        var allowed = target.Type switch
        {
            AuditTargetType.Booking => field is AuditField.Status or AuditField.TableId or AuditField.BranchId,
            AuditTargetType.Order => field is AuditField.FinancialState or AuditField.TotalAmount,
            AuditTargetType.OrderDetail => field is AuditField.Quantity or AuditField.UnitPrice or AuditField.OriginalPrice or AuditField.Amount,
            AuditTargetType.Payment => field is AuditField.PaymentState or AuditField.Amount or AuditField.ReceiptReferenceId,
            AuditTargetType.Receipt => field is AuditField.Amount or AuditField.ReceiptReferenceId,
            AuditTargetType.Card => field is AuditField.Points,
            AuditTargetType.BranchAssignment => field is AuditField.BranchId or AuditField.IsActive or AuditField.TargetUserId,
            AuditTargetType.GlobalPolicy => field is AuditField.IsActive or AuditField.TargetUserId or AuditField.PolicyRevision or AuditField.EligibilityEpoch,
            _ => false
        };
        if (!allowed || before == after ||
            field == AuditField.IsActive && (!IsBoolean(before) || !IsBoolean(after)) ||
            field == AuditField.TargetUserId && (before is <= 0 || after is <= 0))
            throw new ArgumentException("Invalid typed audit change.");

        Target = target;
        Field = field;
        Before = before;
        After = after;
    }

    private static bool IsBoolean(long? value) => value is null or 0 or 1;
}

public enum LedgerActorKind { User = 1, Service }

public sealed record LedgerActor(LedgerActorKind Kind, long Id);

public sealed record CommandIntent
{
    public CommandKey Key { get; }
    public string Action { get; }
    public LedgerActor Actor { get; }
    public AuditTarget Target { get; }
    public string PayloadDigest { get; }
    public Guid CorrelationId { get; }
    public string Step { get; }

    public CommandIntent(CommandKey key, string action, LedgerActor actor, AuditTarget target,
        ReadOnlyMemory<byte> json, Guid correlationId, string step = "main")
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(actor);
        if (!Enum.IsDefined(actor.Kind) || actor.Id <= 0 || correlationId == Guid.Empty)
            throw new ArgumentException("Actor and correlation are required.");
        target.Validate();
        Key = key;
        Action = LedgerIdentifier.Require(action, 64);
        Actor = actor;
        Target = target;
        PayloadDigest = CanonicalPayload.Digest(json);
        CorrelationId = correlationId;
        Step = LedgerIdentifier.Require(step, 32);
    }
}

public readonly record struct DurableResult(long TargetId, long Version);
public sealed record CommandMutation(DurableResult Result, IReadOnlyList<TypedChange> Changes);
public enum CommandStatus { NotStarted, Committed, Replayed, Forbidden, Conflict, RolledBack, CommitUnknown }
public sealed record CommandOutcome(CommandStatus Status, DurableResult? Result = null, Exception? Failure = null);

// The caller supplies server-verified identity and an authority check using the
// same unit of work. A non-null revision means authorized for this action and target.
// Callers own the required authority consistency until the operation completes.
public delegate ValueTask<long?> CheckCommandAuthority<TUnit>(TUnit unit, CommandIntent intent, CancellationToken token);

public interface ICommandLedgerStore<TUnit>
{
    // Serialize by key until disposal/commit. Any business mutation must enlist in this transaction.
    // Delegates must not commit, dispose this unit, or perform external side effects.
    ValueTask<ICommandLedgerTransaction<TUnit>> BeginAsync(CommandKey key, CancellationToken token);
}

public interface ICommandLedgerTransaction<out TUnit> : IAsyncDisposable
{
    TUnit Unit { get; }
    ValueTask<CommandLedgerEntry?> FindAsync(CancellationToken token);
    // Flush mutation and audit, without committing.
    ValueTask SaveAsync(CommandLedgerEntry entry, CancellationToken token);
    ValueTask RollbackAsync(CancellationToken token);
    ValueTask CommitAsync(CancellationToken token);
}

