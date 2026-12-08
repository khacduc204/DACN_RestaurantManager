using System.Data.Common;
using System.Reflection;
using System.Runtime.CompilerServices;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using static AdditionalOrderSqlTrace;

internal sealed class AdditionalOrderEvidenceProbe(string run, string fixture)
    : DbCommandInterceptor
{
    internal sealed record PaymentRead(long Id, int IdOrder, MomoPaymentState State, long Amount,
        string RequestId, string MomoOrderId, long? TransId);

    private sealed record ReaderIdentity(Guid CommandId, DbContextId ContextId, TransactionIdentity Transaction);
    private static readonly ConditionalWeakTable<DbContext, AdditionalOrderEvidenceProbe> Contexts = new();
    public static IMaterializationInterceptor Materializer { get; } = new PaymentMaterializer();
    private readonly List<PaymentRead> payments = [];
    public IReadOnlyList<PaymentRead> Payments => payments;
    public Stamp? ReadStarted { get; private set; }
    public Stamp? ReadReturned { get; private set; }
    public Stamp? ReadCompleted { get; private set; }
    public Stamp? LastMaterialized { get; private set; }
    public TransactionIdentity? Transaction => reader?.Transaction;
    private ReaderIdentity? reader;
    private AdditionalOrderSqlTrace? writerTrace;

    public void Attach(KDContext context, AdditionalOrderSqlTrace trace)
    {
        if (writerTrace != null) throw new InvalidOperationException("Payment probe is already assigned to a writer.");
        writerTrace = trace;
        Contexts.Add(context, this);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains("[tblMomoPayment]", StringComparison.Ordinal))
        {
            if (reader != null) throw new InvalidOperationException("Unexpected second payment evidence reader.");
            if (data.Context == null || writerTrace?.Current is not { } transaction)
                throw new InvalidOperationException("Missing Create reader identity.");
            reader = new(data.CommandId, data.Context.ContextId, transaction);
            VerifyIdentity(command, data.Context, data.ConnectionId);
            ReadStarted = Stamp.Now();
            Log("before-reader", ReadStarted, command.CommandText);
        }
        return ValueTask.FromResult(result);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData data,
        DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (data.CommandId == reader?.CommandId)
        {
            VerifyIdentity(command, data.Context, data.ConnectionId);
            ReadReturned = Stamp.Now();
            Log("reader-returned", ReadReturned);
        }
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult DataReaderDisposing(DbCommand command, DataReaderDisposingEventData data,
        InterceptionResult result)
    {
        if (data.CommandId == reader?.CommandId)
        {
            VerifyIdentity(command, data.Context, data.ConnectionId);
            ReadCompleted = Stamp.Now();
            Log("reader-disposing", ReadCompleted, rows: data.ReadCount);
        }
        return result;
    }

    private void RecordPayment(DbContext context, tblMomoPayment payment)
    {
        if (reader is not { } active || ReadReturned == null || ReadCompleted != null)
            throw new InvalidOperationException("Payment materialized outside the Create evidence reader.");
        var sql = (SqlConnection)context.Database.GetDbConnection();
        if (active.ContextId != context.ContextId || active.Transaction.ClientConnectionId != sql.ClientConnectionId ||
            active.Transaction.Spid != sql.ServerProcessId ||
            active.Transaction.EfTransactionId != context.Database.CurrentTransaction?.TransactionId)
            throw new InvalidOperationException("Payment materialization identity differs from the reader.");
        var row = new PaymentRead(payment.Id, payment.IdOrder, payment.State, payment.Amount,
            payment.RequestId, payment.MomoOrderId, payment.TransId);
        payments.Add(row);
        LastMaterialized = Stamp.Now();
        Log("payment-materialized", LastMaterialized, row: row);
    }

    private void VerifyIdentity(DbCommand command, DbContext? context, Guid connectionId)
    {
        if (reader is not { } active || context == null || active.ContextId != context.ContextId ||
            command.Connection is not SqlConnection sql || active.Transaction.ClientConnectionId != sql.ClientConnectionId ||
            active.Transaction.Spid != sql.ServerProcessId || active.Transaction.EfConnectionId != connectionId ||
            active.Transaction.EfTransactionId != context.Database.CurrentTransaction?.TransactionId ||
            command.Transaction == null)
            throw new InvalidOperationException("Create evidence identity differs from the transaction trace.");
    }

    private void Log(string phase, Stamp stamp, string? statement = null, int? rows = null, PaymentRead? row = null) =>
        Write(new { run, fixture, phase, stamp, reader, statement, rows, row });

    private sealed class PaymentMaterializer : IMaterializationInterceptor
    {
        public object InitializedInstance(MaterializationInterceptionData data, object entity)
        {
            if (entity is tblMomoPayment payment && Contexts.TryGetValue(data.Context, out var probe))
                probe.RecordPayment(data.Context, payment);
            return entity;
        }
    }

    // Test-only access to the internal production reader. This is a separate classifier check,
    // never a substitute for what materialized in the Create context.
    public static async Task<OrderFinancialEvidence> ClassifyFixtureAsync(KDContext db, int bookingId, int orderId)
    {
        var booking = await db.tblBooking.AsNoTracking().SingleAsync(b => b.IdBooking == bookingId);
        var order = await db.tblOrder.AsNoTracking().Include(o => o.tblOrder_detail)
            .SingleAsync(o => o.IdBooking == bookingId && o.IdOrder == orderId);
        var type = typeof(BookingOrderGuards).Assembly.GetType("KD_Restaurant.Services.BookingFinancialEvidence", true)!;
        var reader = type.GetMethod("ReadAsync", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Production evidence reader signature changed.");
        var settlement = new MomoSettlementService(db, Fixture.Gateway(), new MembershipService(db));
        var task = (Task<Dictionary<int, OrderFinancialEvidence>>)reader.Invoke(null,
            new object[] { db, settlement, booking, new[] { order } })!;
        return (await task)[orderId];
    }
}
