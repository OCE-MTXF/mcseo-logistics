using Microsoft.Data.Sqlite;

namespace Logistics.Api.Data;

public sealed class Db
{
    private readonly string _connectionString;

    public Db(string databasePath)
    {
        DatabasePath = databasePath;
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            // WAL lets readers and the writer coexist without shared-cache table locks.
            Cache = SqliteCacheMode.Private,
            ForeignKeys = true,
            DefaultTimeout = 5,
            Pooling = true
        }.ToString();
    }

    public string DatabasePath { get; }

    public async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}

public static class DbUtil
{
    public static SqliteCommand Command(
        SqliteConnection connection,
        string sql,
        SqliteTransaction? transaction = null,
        params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        if (transaction is not null) command.Transaction = transaction;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        return command;
    }

    public static async Task<int> ExecuteAsync(
        SqliteConnection connection,
        string sql,
        SqliteTransaction? transaction = null,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(connection, sql, transaction, parameters);
        return await command.ExecuteNonQueryAsync();
    }

    public static async Task<object?> ScalarAsync(
        SqliteConnection connection,
        string sql,
        SqliteTransaction? transaction = null,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(connection, sql, transaction, parameters);
        var result = await command.ExecuteScalarAsync();
        return result is DBNull ? null : result;
    }

    public static string? GetNullableString(this SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static int? GetNullableInt(this SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
}

public static class AppPaths
{
    public static string ResolveSchemaPath(string contentRoot)
    {
        var configured = Environment.GetEnvironmentVariable("APP_SCHEMA_PATH");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var full = Path.GetFullPath(configured, contentRoot);
            if (File.Exists(full)) return full;
            throw new FileNotFoundException($"APP_SCHEMA_PATH 指向的 schema 不存在: {full}");
        }

        foreach (var candidate in Candidates(contentRoot, Path.Combine("db", "schema.sql")))
        {
            if (File.Exists(candidate)) return candidate;
        }

        throw new FileNotFoundException("找不到 网页后端/db/schema.sql，请设置 APP_SCHEMA_PATH。");
    }

    public static string ResolveDbPath(string contentRoot, string schemaPath)
    {
        var configured = Environment.GetEnvironmentVariable("APP_DB_PATH");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured, contentRoot);
        }

        var backendRoot = Directory.GetParent(Path.GetDirectoryName(schemaPath)!)?.FullName
                          ?? Path.GetDirectoryName(schemaPath)!;
        return Path.Combine(backendRoot, "data", "logistics.db");
    }

    public static string? ResolveItemsSamplePath(string schemaPath)
    {
        var backendRoot = Directory.GetParent(Path.GetDirectoryName(schemaPath)!)?.FullName
                          ?? Path.GetDirectoryName(schemaPath)!;
        var path = Path.Combine(backendRoot, "data", "items.sample.json");
        return File.Exists(path) ? path : null;
    }

    public static string? ResolveFrontendPath(string contentRoot)
    {
        var configured = Environment.GetEnvironmentVariable("FRONTEND_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var full = Path.GetFullPath(configured, contentRoot);
            if (Directory.Exists(full)) return full;
        }

        foreach (var candidate in Candidates(contentRoot, Path.Combine("网页前端", "public")))
        {
            if (Directory.Exists(candidate)) return candidate;
        }

        return null;
    }

    private static IEnumerable<string> Candidates(string start, string relative)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { start, AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(Path.GetFullPath(root));
            for (var i = 0; i < 10 && directory is not null; i++, directory = directory.Parent)
            {
                var direct = Path.GetFullPath(Path.Combine(directory.FullName, relative));
                if (seen.Add(direct)) yield return direct;

                var underBackend = Path.GetFullPath(Path.Combine(directory.FullName, "网页后端", "..", relative));
                if (seen.Add(underBackend)) yield return underBackend;
            }
        }
    }
}
