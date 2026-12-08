using System.Collections.Concurrent;
using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace KD_Restaurant.Services;

// Cache only complete successful inspections, scoped to the exact connection and EF model.
// No DbContext, connection, transaction, failed task or missing-schema result is retained.
internal static class PaymentSchemaVerificationCache
{
    private sealed class Entry
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Verified;
    }
    private static readonly ConcurrentDictionary<(string Store, string Connection, IModel Model), Entry> Entries = new();

    public static async Task<bool> VerifyAsync(KDContext db, string store, Func<KDContext, Task<bool>> inspect)
    {
        if (!db.Database.IsSqlServer()) return await inspect(db);
        var connection = db.Database.GetDbConnection();
        var key = (store, connection.ConnectionString, db.Model);
        var entry = Entries.GetOrAdd(key, _ => new Entry());
        await entry.Gate.WaitAsync();
        try
        {
            if (entry.Verified) return true;
            var logger=db.GetService<ILoggerFactory>().CreateLogger(nameof(PaymentSchemaVerificationCache));
            var timer=System.Diagnostics.Stopwatch.StartNew();
            logger.LogInformation("Starting {Store} schema verification on {Server}/{Database}.",store,connection.DataSource,connection.Database);
            bool available;
            try { available=await inspect(db); }
            catch(Exception ex)
            {
                // Log the failing verifier and elapsed time, never SQL payloads or connection credentials.
                logger.LogError("{Store} schema verification failed after {ElapsedMs} ms ({FailureType}); validation remains required.",store,timer.ElapsedMilliseconds,ex.GetType().Name);
                throw;
            }
            logger.LogInformation("{Store} schema verification completed in {ElapsedMs} ms; Available={Available}.",store,timer.ElapsedMilliseconds,available);
            if (available && db.Database.CurrentTransaction == null && System.Transactions.Transaction.Current == null)
                entry.Verified = true;
            return available;
        }
        finally { entry.Gate.Release(); }
    }
}
