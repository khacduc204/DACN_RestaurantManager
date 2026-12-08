using System.Globalization;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using static MembershipSqlHarness;

internal static class MembershipSqlEvidence
{
    internal enum CaseEObservation
    {
        BLOCKING_OBSERVED,
        CONTENDER_COMPLETED_WITHOUT_OBSERVED_BLOCKING,
        EVIDENCE_INCOMPLETE
    }

    internal static async Task<CaseEObservation> ObserveCaseEAsync(SqlConnection observer, string run,
        AdditionalOrderSqlTrace.TransactionIdentity holder, AdditionalOrderSqlTrace.TransactionIdentity waiter,
        Task writer)
    {
        if (holder.Spid == waiter.Spid || observer.ServerProcessId == holder.Spid || observer.ServerProcessId == waiter.Spid ||
            holder.ClientConnectionId == waiter.ClientConnectionId || holder.SqlTransactionId == waiter.SqlTransactionId)
            return CaseEObservation.EVIDENCE_INCOMPLETE;

        using var deadline = new CancellationTokenSource(MembershipSqlCases.Deadline);
        await using var command = observer.CreateCommand();
        command.CommandTimeout = 5;
        command.CommandText = """
            SELECT r.session_id AS waiter_spid, r.transaction_id AS waiter_transaction_id,
                   r.connection_id AS waiter_server_connection_id, r.blocking_session_id,
                   r.wait_type, r.wait_time AS wait_ms, r.wait_resource,
                   SUBSTRING(t.text, r.statement_start_offset / 2 + 1,
                             (CASE WHEN r.statement_end_offset = -1 THEN DATALENGTH(t.text)
                                   ELSE r.statement_end_offset END - r.statement_start_offset) / 2 + 1) AS statement,
                   holder_connection.connection_id AS holder_server_connection_id,
                   holder_transaction.transaction_id AS holder_transaction_id,
                   matched.resource_type, matched.resource_associated_entity_id,
                   matched.resource_description, matched.resource_lock_partition,
                   matched.blocker_mode, matched.waiter_mode, matched.waiter_status,
                   matched.blocker_transaction_id, matched.blocker_server_connection_id
            FROM (VALUES (1)) AS sample(n)
            LEFT JOIN sys.dm_exec_requests r ON r.session_id = @waiter AND r.database_id = DB_ID()
            LEFT JOIN sys.dm_tran_session_transactions holder_transaction
                ON holder_transaction.session_id = @holder AND holder_transaction.transaction_id = @holderTransaction
            LEFT JOIN sys.dm_exec_connections holder_connection ON holder_connection.session_id = @holder
            OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) t
            OUTER APPLY (
                SELECT TOP (1) w.resource_type, w.resource_associated_entity_id, w.resource_description,
                       w.resource_lock_partition, b.request_mode AS blocker_mode, w.request_mode AS waiter_mode,
                       w.request_status AS waiter_status, bt.transaction_id AS blocker_transaction_id,
                       bc.connection_id AS blocker_server_connection_id
                FROM sys.dm_tran_locks w
                JOIN sys.dm_os_waiting_tasks wt ON wt.session_id = w.request_session_id
                    AND wt.blocking_session_id = r.blocking_session_id AND wt.resource_address = w.lock_owner_address
                JOIN sys.dm_tran_locks b ON b.request_session_id = r.blocking_session_id
                    AND b.resource_database_id = w.resource_database_id AND b.resource_type = w.resource_type
                    AND ISNULL(b.resource_subtype, '') = ISNULL(w.resource_subtype, '')
                    AND b.resource_lock_partition = w.resource_lock_partition
                    AND b.resource_associated_entity_id = w.resource_associated_entity_id
                    AND ISNULL(b.resource_description, '') = ISNULL(w.resource_description, '')
                JOIN sys.dm_tran_session_transactions bt ON bt.session_id = b.request_session_id
                    AND bt.transaction_id = b.request_owner_id
                JOIN sys.dm_exec_connections bc ON bc.session_id = b.request_session_id
                WHERE w.resource_database_id = DB_ID() AND w.request_session_id = @waiter
                    AND w.request_owner_type = 'TRANSACTION' AND w.request_owner_id = @waiterTransaction
                    AND w.request_status IN ('WAIT', 'CONVERT') AND b.request_owner_type = 'TRANSACTION'
                    AND b.request_status = 'GRANT'
            ) matched
            """;
        command.Parameters.AddWithValue("@holder", holder.Spid);
        command.Parameters.AddWithValue("@holderTransaction", holder.SqlTransactionId);
        command.Parameters.AddWithValue("@waiter", waiter.Spid);
        command.Parameters.AddWithValue("@waiterTransaction", waiter.SqlTransactionId);

        try
        {
            while (true)
            {
                var sample = new Dictionary<string, object?>(StringComparer.Ordinal);
                await using (var rows = await command.ExecuteReaderAsync(deadline.Token))
                {
                    if (!await rows.ReadAsync(deadline.Token)) return CaseEObservation.EVIDENCE_INCOMPLETE;
                    for (var i = 0; i < rows.FieldCount; i++)
                        sample.Add(rows.GetName(i), rows.IsDBNull(i) ? null : rows.GetValue(i));
                    if (await rows.ReadAsync(deadline.Token)) return CaseEObservation.EVIDENCE_INCOMPLETE;
                }
                Log("case-e-dmv", new { run, stamp = AdditionalOrderSqlTrace.Stamp.Now(), holder, waiter,
                    observerSpid = observer.ServerProcessId, observer.ClientConnectionId, sample });

                var blocker = Convert.ToInt32(sample["blocking_session_id"]);
                if (sample["holder_server_connection_id"] is not Guid ||
                    sample["holder_transaction_id"] is not long holderId || holderId != holder.SqlTransactionId ||
                    blocker < 0)
                    return CaseEObservation.EVIDENCE_INCOMPLETE;
                if (blocker > 0)
                    return Convert.ToInt32(sample["waiter_spid"]) == waiter.Spid &&
                        sample["waiter_transaction_id"] is long waiterId && waiterId == waiter.SqlTransactionId &&
                        sample["waiter_server_connection_id"] is Guid && sample["statement"] is string statement &&
                        !string.IsNullOrWhiteSpace(statement) && sample["wait_type"] is string wait &&
                        wait.StartsWith("LCK_M_", StringComparison.Ordinal) && sample["wait_resource"] is string resource &&
                        !string.IsNullOrWhiteSpace(resource) && sample["resource_type"] is string &&
                        sample["blocker_transaction_id"] is long blockerId && blockerId > 0 &&
                        (blocker != holder.Spid || blockerId == holder.SqlTransactionId) &&
                        sample["blocker_server_connection_id"] is Guid
                        ? CaseEObservation.BLOCKING_OBSERVED
                        : CaseEObservation.EVIDENCE_INCOMPLETE;
                if (sample["wait_type"] is string unownedWait && unownedWait.StartsWith("LCK_M_", StringComparison.Ordinal))
                    return CaseEObservation.EVIDENCE_INCOMPLETE;
                if (writer.IsCompletedSuccessfully) return CaseEObservation.CONTENDER_COMPLETED_WITHOUT_OBSERVED_BLOCKING;
                if (writer.IsCompleted) return CaseEObservation.EVIDENCE_INCOMPLETE;
                await Task.Delay(50, deadline.Token);
            }
        }
        catch (Exception ex) when (ex is SqlException or OperationCanceledException or InvalidOperationException)
        {
            AdditionalOrderSqlTrace.ReportError(run + "-observer", ex);
            return CaseEObservation.EVIDENCE_INCOMPLETE;
        }
    }

    public static async Task ObserveBlockingAsync(SqlConnection observer, string run, int holder, int waiter, Task waitingWriter,
        bool requireLockEvidence = false)
    {
        using var deadline = new CancellationTokenSource(MembershipSqlCases.Deadline);
        await using var request = observer.CreateCommand();
        request.CommandText = """
            SELECT r.blocking_session_id, r.wait_type, r.wait_time, r.wait_resource,
                   SUBSTRING(t.text, r.statement_start_offset / 2 + 1,
                             (CASE WHEN r.statement_end_offset = -1 THEN DATALENGTH(t.text)
                                   ELSE r.statement_end_offset END - r.statement_start_offset) / 2 + 1)
            FROM sys.dm_exec_requests AS r
            OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS t
            WHERE r.session_id = @waiter AND r.database_id = DB_ID()
            """;
        request.Parameters.AddWithValue("@waiter", waiter);
        while (!waitingWriter.IsCompleted)
        {
            var observed = false;
            await using (var row = await request.ExecuteReaderAsync(deadline.Token))
            {
                if (await row.ReadAsync(deadline.Token) && Convert.ToInt32(row.GetValue(0)) == holder)
                {
                    Log("blocking", new
                    {
                        run, spid = waiter, blocking_session_id = holder,
                        waitType = row.IsDBNull(1) ? null : row.GetString(1),
                        waitMs = row.GetInt32(2), resource = row.GetString(3),
                        sql = row.IsDBNull(4) ? null : row.GetString(4)
                    });
                    observed = true;
                }
            }
            if (observed)
            {
                    await ShowLocksAsync(observer, run, holder, waiter, deadline.Token, requireLockEvidence);
                return;
            }
            await Task.Delay(50, deadline.Token);
        }
        await waitingWriter;
        throw new InvalidOperationException("Contender completed before SQL Server reported blocking.");
    }

    private static async Task ShowLocksAsync(SqlConnection observer, string run, int holder, int waiter, CancellationToken token,
        bool requireLockEvidence, bool strictRead = false)
    {
        try
        {
            await using var locks = observer.CreateCommand();
            locks.CommandText = """
                SELECT l.request_session_id, l.resource_type, l.request_mode, l.request_status,
                       l.resource_description, l.resource_associated_entity_id,
                       OBJECT_NAME(CASE WHEN l.resource_type = 'OBJECT'
                                        THEN TRY_CONVERT(int, l.resource_associated_entity_id)
                                        ELSE p.object_id END), i.name
                FROM sys.dm_tran_locks AS l
                LEFT JOIN sys.partitions AS p ON p.hobt_id = l.resource_associated_entity_id
                LEFT JOIN sys.indexes AS i ON i.object_id = p.object_id AND i.index_id = p.index_id
                WHERE l.resource_database_id = DB_ID() AND l.request_session_id IN (@holder, @waiter)
                ORDER BY l.request_session_id, l.resource_type, l.resource_associated_entity_id
                """;
            locks.Parameters.AddWithValue("@holder", holder);
            locks.Parameters.AddWithValue("@waiter", waiter);
            await using var rows = await locks.ExecuteReaderAsync(token);
            var sawGrant = false;
            var sawWait = false;
            while (await rows.ReadAsync(token))
            {
                sawGrant |= rows.GetInt32(0) == holder && rows.GetString(3) == "GRANT";
                sawWait |= rows.GetInt32(0) == waiter && rows.GetString(3) is "WAIT" or "CONVERT";
                Log("lock", new
                {
                    run, spid = rows.GetInt32(0), resourceType = rows.GetString(1),
                    mode = rows.GetString(2), status = rows.GetString(3),
                    description = rows.GetString(4), resourceId = rows.GetInt64(5),
                    table = rows.IsDBNull(6) ? null : rows.GetString(6),
                    index = rows.IsDBNull(7) ? null : rows.GetString(7)
                });
            }
            if (requireLockEvidence && !(sawGrant && sawWait))
                throw new InvalidOperationException("Required granted and waiting locks were not observed.");
        }
        catch (SqlException ex)
        {
            Log("lock-diagnostics-unavailable", new { run, sqlErrors = SqlErrors(ex) });
            if (requireLockEvidence || strictRead) throw;
        }
    }

    public static async Task<bool> AssertNoTransactionsAsync(SqlConnection observer, int a, int b)
    {
        await using var command = observer.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.dm_tran_session_transactions WHERE session_id IN (@a, @b)";
        command.Parameters.AddWithValue("@a", a);
        command.Parameters.AddWithValue("@b", b);
        return Convert.ToInt32(await command.ExecuteScalarAsync()) == 0;
    }

    public static async Task ReportDeadlocksAsync(SqlConnection observer, string run, int a, int b, DateTimeOffset since,
        bool requireEvidence = false)
    {
        try
        {
            await using var command = observer.CreateCommand();
            command.CommandTimeout = 5;
            command.CommandText = """
                SELECT CONVERT(nvarchar(max), CONVERT(xml, t.target_data))
                FROM sys.dm_xe_session_targets AS t
                JOIN sys.dm_xe_sessions AS s ON s.address = t.event_session_address
                WHERE s.name = 'system_health' AND t.target_name = 'ring_buffer'
                """;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                if (await command.ExecuteScalarAsync() is not string xml)
                {
                    Log("deadlock-diagnostics-unavailable", new { run, source = "system_health ring_buffer" });
                    if (requireEvidence) throw new InvalidOperationException("system_health evidence is unavailable.");
                    return;
                }
                var matching = XDocument.Parse(xml).Descendants("event")
                    .Where(e => (string?)e.Attribute("name") == "xml_deadlock_report" &&
                        DateTimeOffset.TryParse((string?)e.Attribute("timestamp"), CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal, out var timestamp) && timestamp >= since)
                    .SelectMany(e => e.Descendants("deadlock"))
                    .Where(d => d.Descendants("process").Any(p => (int?)p.Attribute("spid") is int spid && (spid == a || spid == b)))
                    .ToList();
                if (matching.Count > 0)
                {
                    foreach (var graph in matching)
                    {
                        foreach (var entry in graph.Descendants("process"))
                            foreach (var attribute in new[] { "loginname", "hostname", "clientapp" })
                                entry.Attribute(attribute)?.Remove();
                        Log("deadlock-graph", new { run, xml = graph.ToString(SaveOptions.DisableFormatting) });
                    }
                    if (requireEvidence) throw new InvalidOperationException("Deadlock observed in the test window.");
                    return;
                }
                await Task.Delay(500);
            }
            Log("deadlock-graph-not-found", new { run, source = "system_health ring_buffer" });
        }
        catch (Exception ex)
        {
            Log("deadlock-diagnostics-unavailable", new { run, type = ex.GetType().Name, sqlErrors = SqlErrors(ex) });
            if (requireEvidence) throw;
        }
    }
}
