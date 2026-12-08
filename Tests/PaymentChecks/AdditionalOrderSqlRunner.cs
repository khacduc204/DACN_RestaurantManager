using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

internal static class AdditionalOrderSqlRunner
{
    private sealed record Engine(string Name, string Version, string Login);

    public static async Task RunAsync(string[] args)
    {
        if (Environment.Version.Major != 8)
            throw new InvalidOperationException("The Additional Order suite requires the .NET 8 runtime.");
        if (args.Length != 2 || args[0] is not ("preflight" or "run" or "cleanup") ||
            !Regex.IsMatch(args[1], @"\A[0-9a-f]{32}\z"))
            throw new ArgumentException("Expected preflight|run|cleanup followed by a provisioned run ID.");

        var (mode, id) = (args[0], args[1]);
        var instance = $"KD_PaymentChecks_{id[..8]}";
        var catalog = $"KD_AdditionalOrderChecks_{id}";
        if (instance == "KD_PaymentChecks_bec67a74")
            throw new InvalidOperationException("The retained Phase 3.6 instance is reserved.");
        var root = Path.GetFullPath(Path.Combine("Tests", "PaymentChecks", ".artifacts", "additional-orders", id));
        for (var directory = new DirectoryInfo(root); directory != null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Reparse points are forbidden in the fixture path.");
        if (File.ReadAllText(Path.Combine(root, "provisioned.txt")).Trim() != id)
            throw new InvalidOperationException("Provisioning record does not match this run.");
        using var operationLock = new FileStream(Path.Combine(root, "operation.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var dataPath = Path.Combine(root, catalog + ".mdf");
        var logPath = Path.Combine(root, catalog + "_log.ldf");
        var identityPath = Path.Combine(root, "engine.json");
        var ownerPath = Path.Combine(root, "catalog-owner.txt");
        var settings = new SqlConnectionStringBuilder
        {
            DataSource = $@"(localdb)\{instance}", InitialCatalog = "master", IntegratedSecurity = true,
            ConnectTimeout = 10, ConnectRetryCount = 0, Pooling = false, TrustServerCertificate = true
        };
        await using var master = new SqlConnection(settings.ConnectionString);
        await master.OpenAsync();
        var engine = await ReadEngineAsync(master);
        if (!engine.Version.StartsWith("15.", StringComparison.Ordinal))
            throw new InvalidOperationException("This baseline requires SQL Server 2019 LocalDB.");
        if (mode != "preflight" && JsonSerializer.Deserialize<Engine>(File.ReadAllText(identityPath)) != engine)
            throw new InvalidOperationException("Runtime identity changed since preflight. Resource retained.");

        if (mode == "cleanup")
        {
            await CleanupAsync(master, catalog, dataPath, logPath, ownerPath);
            return;
        }

        if (Convert.ToInt32(await ScalarAsync(master, "SELECT COUNT(*) FROM sys.databases WHERE database_id > 4")) != 0 ||
            File.Exists(dataPath) || File.Exists(logPath) || File.Exists(ownerPath))
            throw new InvalidOperationException("A fresh test instance and unused catalog paths are required.");
        await using (var observer = new SqlConnection(settings.ConnectionString))
        {
            await observer.OpenAsync();
            if (await ReadEngineAsync(observer) != engine || observer.ServerProcessId == master.ServerProcessId)
                throw new InvalidOperationException("Observer identity or session is invalid.");
            await ScalarAsync(observer, "SELECT COUNT(*) FROM sys.dm_exec_requests");
            await ScalarAsync(observer, "SELECT COUNT(*) FROM sys.dm_tran_locks");
            await ScalarAsync(observer, "SELECT COUNT(*) FROM sys.dm_tran_session_transactions");
            if (await ScalarAsync(observer, """
                SELECT CONVERT(nvarchar(max), t.target_data)
                FROM sys.dm_xe_sessions s JOIN sys.dm_xe_session_targets t ON s.address = t.event_session_address
                WHERE s.name = 'system_health' AND t.target_name = 'ring_buffer'
                """) is not string)
                throw new InvalidOperationException("Required deadlock evidence unavailable: system_health ring_buffer.");
            Console.WriteLine(JsonSerializer.Serialize(new { stage = "preflight", engine, catalog,
                master = master.ServerProcessId, observer = observer.ServerProcessId }));
        }
        if (mode == "preflight")
        {
            File.WriteAllText(identityPath, JsonSerializer.Serialize(engine));
            return;
        }

        // The catalog name comes from a GUID. SQL file paths are quoted as SQL literals.
        await ScalarAsync(master, $"CREATE DATABASE [{catalog}] ON PRIMARY (NAME=N'{catalog}', FILENAME={Literal(dataPath)}) " +
            $"LOG ON (NAME=N'{catalog}_log', FILENAME={Literal(logPath)})");
        Console.WriteLine($"Retained catalog: {catalog}. Artifact directory: {root}");
        var ownership = await ReadOwnershipAsync(master, catalog, dataPath, logPath);
        File.WriteAllText(ownerPath, ownership.ToString("D"));
        settings.InitialCatalog = catalog;
        var options = new DbContextOptionsBuilder<KDContext>().UseSqlServer(settings.ConnectionString,
            sql => sql.CommandTimeout(8)).Options;
        await using (var fixture = new KDContext(options))
        {
            await fixture.Database.OpenConnectionAsync();
            if (await ReadEngineAsync((SqlConnection)fixture.Database.GetDbConnection()) != engine)
                throw new InvalidOperationException("SQL runtime identity changed after catalog creation.");
            await fixture.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
        }
        await AdditionalOrderSqlChecks.RunAsync(options);
    }

    private static async Task<Engine> ReadEngineAsync(SqlConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 8;
        command.CommandText = """
            SELECT CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')),
                   CONVERT(nvarchar(128), SERVERPROPERTY('ProductVersion')), ORIGINAL_LOGIN(),
                   CONVERT(int, SERVERPROPERTY('IsLocalDB')), IS_SRVROLEMEMBER('sysadmin')
            """;
        await using var row = await command.ExecuteReaderAsync();
        if (!await row.ReadAsync() || row.IsDBNull(3) || row.GetInt32(3) != 1 || row.IsDBNull(4) || row.GetInt32(4) != 1 ||
            !string.Equals(row.GetString(2), $@"{Environment.UserDomainName}\{Environment.UserName}", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Expected a private LocalDB session owned by the current Windows account.");
        return new Engine(row.GetString(0), row.GetString(1), row.GetString(2));
    }

    private static async Task<Guid> ReadOwnershipAsync(SqlConnection master, string catalog, string dataPath, string logPath)
    {
        await using var command = master.CreateCommand();
        command.CommandTimeout = 8;
        command.CommandText = """
            SELECT d.service_broker_guid, f.type, f.physical_name
            FROM sys.databases d JOIN sys.master_files f ON f.database_id = d.database_id
            WHERE d.name = @catalog AND d.database_id > 4 ORDER BY f.type
            """;
        command.Parameters.AddWithValue("@catalog", catalog);
        await using var row = await command.ExecuteReaderAsync();
        if (!await row.ReadAsync() || row.GetByte(1) != 0 ||
            !row.GetString(2).Equals(dataPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Catalog data path verification failed. Resource retained.");
        var identity = row.GetGuid(0);
        if (!await row.ReadAsync() || row.GetByte(1) != 1 ||
            !row.GetString(2).Equals(logPath, StringComparison.OrdinalIgnoreCase) || await row.ReadAsync())
            throw new InvalidOperationException("Catalog log path verification failed. Resource retained.");
        return identity;
    }

    private static async Task CleanupAsync(SqlConnection master, string catalog, string dataPath, string logPath, string ownerPath)
    {
        if (!Guid.TryParse(File.ReadAllText(ownerPath), out var owner) ||
            await ReadOwnershipAsync(master, catalog, dataPath, logPath) != owner)
            throw new InvalidOperationException("Catalog ownership could not be verified. Resource retained.");
        // No SINGLE_USER or forced disconnect. SQL Server refuses a drop while the catalog is in use.
        await ScalarAsync(master, $"DROP DATABASE [{catalog}]");
        Console.WriteLine($"Explicit cleanup dropped {catalog}. Instance, logs and provisioning records retained.");
    }

    private static string Literal(string value) => "N'" + value.Replace("'", "''") + "'";

    private static async Task<object?> ScalarAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 15;
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }
}
