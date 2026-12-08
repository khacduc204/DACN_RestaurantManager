using System.Data.Common;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

internal static class MembershipSqlHarness
{
    public const string Mode = "--sqlserver-membership-lock-checks";
    private const string PreflightOption = "--preflight-only";
    private const string ConnectionVariable = "KD_MEMBERSHIP_SQL_TEST_CONNECTION";
    private const string ServerVariable = "KD_MEMBERSHIP_SQL_EXPECTED_SERVER";
    private const string VersionVariable = "KD_MEMBERSHIP_SQL_EXPECTED_VERSION";

    public static async Task<int> RunAsync(string[] args)
    {
        var preflightOnly = args.Length == 2 && args.Contains(PreflightOption, StringComparer.OrdinalIgnoreCase);
        if (args.Length != 1 && !preflightOnly)
        {
            Log("blocked", new { reason = $"Use {Mode} by itself or with {PreflightOption}." });
            return 2;
        }

        SqlConnectionStringBuilder target;
        try { target = ReadTarget(); }
        catch (Exception ex) when (ex is UnsafeTargetException or ArgumentException or FormatException)
        {
            Log("blocked", new { reason = ex is UnsafeTargetException ? ex.Message : $"Invalid {ConnectionVariable}." });
            return 2;
        }

        var stage = "preflight";
        try
        {
            var database = target.InitialCatalog;
            var masterSettings = new SqlConnectionStringBuilder(target.ConnectionString) { InitialCatalog = "master" };
            await using var master = new SqlConnection(masterSettings.ConnectionString);
            await master.OpenAsync();
            var initial = await ReadSessionAsync(master);
            ValidateMaster(initial, target);
            var runtime = initial.Engine;
            Log("runtime-identity-captured", new { runtime, catalog = database, endpoint = target.DataSource });

            await VerifyObserverAsync(masterSettings, master.ServerProcessId, runtime);

            await using var provisioner = new SqlConnection(masterSettings.ConnectionString);
            await provisioner.OpenAsync();
            var verified = await RequireSessionAsync(provisioner, runtime, "master");
            ValidateMaster(verified, target);
            Log("preflight-passed", new { server = runtime.Server, engineVersion = runtime.Version, runtime, catalog = database,
                userDatabaseCount = verified.UserDatabaseCount, testCatalogCreated = false, concurrencyCasesStarted = 0 });
            if (preflightOnly) return 0;

            await using (var create = provisioner.CreateCommand())
            {
                // The catalog passed a strict ASCII name pattern. CREATE fails if that name already exists.
                create.CommandText = $"CREATE DATABASE [{database}]";
                await create.ExecuteNonQueryAsync();
            }
            stage = "new-database";
            Log("database-created", new { database, engineVersion = runtime.Version, runtime });

            var connectionGuard = new RuntimeConnectionGuard(runtime, database);
            await using (var db = OpenContext(target.ConnectionString, connectionGuard))
            {
                await db.Database.OpenConnectionAsync();
                await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
            }

            stage = "cases";
            return await MembershipSqlCases.RunAsync(target.ConnectionString, runtime, connectionGuard) ? 0 : 1;
        }
        catch (Exception ex)
        {
            Log(stage == "preflight" ? "blocked" : "harness-failed", new
            {
                stage, type = ex.GetType().Name, sqlErrors = SqlErrors(ex),
                reason = ex is UnsafeTargetException ? ex.Message : null
            });
            return stage == "preflight" ? 2 : 1;
        }
    }

    private static async Task<SqlSession> ReadSessionAsync(DbConnection connection, CancellationToken token = default)
    {
        await using var identity = connection.CreateCommand();
        identity.CommandTimeout = 10;
        identity.CommandText = """
            SELECT CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')),
                   CONVERT(nvarchar(128), SERVERPROPERTY('ProductVersion')),
                   COALESCE(CONVERT(int, SERVERPROPERTY('IsLocalDB')), 0),
                   COALESCE(CONVERT(nvarchar(128), SERVERPROPERTY('InstanceName')), N''),
                   COALESCE(IS_SRVROLEMEMBER('sysadmin'), 0), DB_NAME(),
                   (SELECT COUNT(*) FROM sys.databases WHERE database_id > 4),
                   COALESCE(CONVERT(nvarchar(128), @@SERVERNAME), N''),
                   ORIGINAL_LOGIN()
            """;
        await using var row = await identity.ExecuteReaderAsync(token);
        if (!await row.ReadAsync(token) || row.IsDBNull(0) || row.IsDBNull(1) || row.IsDBNull(8))
            throw new UnsafeTargetException("The SQL Server session did not establish an engine identity.");
        return new(new(row.GetString(0), row.GetString(1), row.GetInt32(2) == 1, row.GetString(3),
            row.GetString(7), row.GetString(8)), row.GetString(5), row.GetInt32(4) == 1, row.GetInt32(6));
    }

    private static void ValidateMaster(SqlSession session, SqlConnectionStringBuilder target)
    {
        var engine = session.Engine;
        if (session.Catalog != "master" || !session.IsSysadmin || session.UserDatabaseCount != 0 ||
            engine.Instance.Equals("SQLEXPRESS", StringComparison.OrdinalIgnoreCase) ||
            engine.Server.EndsWith(@"\SQLEXPRESS", StringComparison.OrdinalIgnoreCase))
            throw new UnsafeTargetException("Identity check requires master on a verified empty test instance with sysadmin visibility.");
        var localDb = target.DataSource.StartsWith(@"(localdb)\", StringComparison.OrdinalIgnoreCase);
        if (localDb != engine.IsLocalDb || (!localDb && !string.Equals(engine.Server,
                Environment.GetEnvironmentVariable(ServerVariable), StringComparison.OrdinalIgnoreCase)))
            throw new UnsafeTargetException("The engine identity does not match the isolated endpoint.");
        var expectedVersion = Environment.GetEnvironmentVariable(VersionVariable);
        if ((engine.IsLocalDb && !engine.Version.StartsWith("15.", StringComparison.Ordinal)) ||
            (!string.IsNullOrWhiteSpace(expectedVersion) && engine.Version != expectedVersion))
            throw new UnsafeTargetException("Unexpected engine version. LocalDB runs require SQL Server 2019.");
        if (engine.IsLocalDb && !engine.Login.Equals(
                $@"{Environment.UserDomainName}\{Environment.UserName}", StringComparison.OrdinalIgnoreCase))
            throw new UnsafeTargetException("LocalDB login does not match the Windows account running the harness.");
    }

    private static async Task<SqlSession> RequireSessionAsync(DbConnection connection, EngineIdentity expected,
        string catalog, CancellationToken token = default)
    {
        var session = await ReadSessionAsync(connection, token);
        if (session.Engine != expected || session.Catalog != catalog || !session.IsSysadmin)
        {
            Log("runtime-identity-mismatch", new { expected, observed = session.Engine, catalog = session.Catalog });
            throw new UnsafeTargetException("Runtime identity changed. Re-run preflight on the verified test endpoint.");
        }
        return session;
    }

    private static async Task VerifyObserverAsync(SqlConnectionStringBuilder settings, int masterSpid, EngineIdentity runtime)
    {
        await using var observer = new SqlConnection(settings.ConnectionString);
        await observer.OpenAsync();
        await RequireSessionAsync(observer, runtime, "master");
        if (observer.ServerProcessId == masterSpid)
            throw new UnsafeTargetException("Observer must use a separate SQL Server session.");

        await using var command = observer.CreateCommand();
        command.CommandTimeout = 10;
        command.CommandText = """
            SELECT (SELECT COUNT(*) FROM sys.dm_exec_requests WHERE session_id = @masterSpid),
                   (SELECT COUNT(*) FROM sys.dm_tran_locks WHERE request_session_id = @masterSpid),
                   (SELECT COUNT(*)
                    FROM sys.dm_xe_sessions AS s
                    JOIN sys.dm_xe_session_targets AS t ON t.event_session_address = s.address
                    WHERE s.name = N'system_health' AND t.target_name = N'ring_buffer'),
                   (SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE session_id = @masterSpid);
            """;
        command.Parameters.AddWithValue("@masterSpid", masterSpid);
        await using var row = await command.ExecuteReaderAsync();
        if (!await row.ReadAsync() || row.GetInt32(3) != 1)
            throw new UnsafeTargetException("Observer could not read the required SQL Server diagnostics.");
        Log("observer-verified", new { masterSpid, observerSpid = observer.ServerProcessId,
            requestsDmvReadable = true, locksDmvReadable = true, extendedEventsDmvReadable = true,
            systemHealthRingBufferAvailable = row.GetInt32(2) > 0 });
    }

    private static SqlConnectionStringBuilder ReadTarget()
    {
        var raw = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(raw))
            throw new UnsafeTargetException($"Set {ConnectionVariable} to a dedicated SQL Server test connection.");
        var target = new SqlConnectionStringBuilder(raw);
        if (!Regex.IsMatch(target.InitialCatalog, @"\AKD_MembershipChecks_[0-9a-f]{32}\z"))
            throw new UnsafeTargetException("Initial Catalog must be KD_MembershipChecks_ followed by 32 lowercase hexadecimal characters.");
        if (target.AttachDBFilename.Length != 0 || target.FailoverPartner.Length != 0 || target.UserInstance ||
            target.ApplicationIntent != ApplicationIntent.ReadWrite)
            throw new UnsafeTargetException("Attach files, failover partners, user instances, and read-only routing are not allowed.");
        var localDb = Regex.IsMatch(target.DataSource, @"\A\(localdb\)\\KD_PaymentChecks_[0-9a-f]{8}\z", RegexOptions.IgnoreCase);
        if (localDb && !target.IntegratedSecurity)
            throw new UnsafeTargetException("LocalDB runs require Windows Integrated Security.");
        var tcp = Regex.Match(target.DataSource, @"\Atcp:127\.0\.0\.1,([0-9]{4,5})\z", RegexOptions.IgnoreCase);
        if (!localDb && (!tcp.Success || !int.TryParse(tcp.Groups[1].Value, out var port) || port is < 1024 or > 65535 ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ServerVariable))))
            throw new UnsafeTargetException($"Use a disposable named LocalDB instance or an explicit loopback TCP port and {ServerVariable}.");
        target.Pooling = false;
        target.ConnectRetryCount = 0;
        target.ConnectTimeout = 10;
        target.ApplicationName = "KD Membership Lock Checks";
        return target;
    }

    internal static KDContext OpenContext(string connectionString, params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<KDContext>().UseSqlServer(connectionString, opt => opt.CommandTimeout(20))
            .AddInterceptors(interceptors).Options);

    internal static int[] SqlErrors(Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
            if (current is SqlException sql)
                return sql.Errors.Cast<SqlError>().Select(error => error.Number).ToArray();
        return [];
    }

    internal static void Log(string name, object data) =>
        Console.WriteLine(JsonSerializer.Serialize(new { @event = name, utc = DateTimeOffset.UtcNow, data }));

    internal sealed record EngineIdentity(string Server, string Version, bool IsLocalDb, string Instance, string RegisteredServer, string Login);

    private sealed record SqlSession(EngineIdentity Engine, string Catalog, bool IsSysadmin, int UserDatabaseCount);

    internal sealed class RuntimeConnectionGuard(EngineIdentity expected, string catalog) : DbConnectionInterceptor
    {
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
            RequireSessionAsync(connection, expected, catalog).GetAwaiter().GetResult();

        public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default) =>
            await RequireSessionAsync(connection, expected, catalog, cancellationToken);
    }

    private sealed class UnsafeTargetException(string message) : Exception(message);
}
