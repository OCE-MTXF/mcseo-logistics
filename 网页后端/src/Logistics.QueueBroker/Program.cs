using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Logistics.Contracts;
using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls($"http://127.0.0.1:{Environment.GetEnvironmentVariable("QUEUE_PORT") ?? "8788"}");
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.PropertyNameCaseInsensitive = true;
});

var app = builder.Build();
var token = Environment.GetEnvironmentVariable("QUEUE_INTERNAL_TOKEN") ?? "dev-queue-token";
var dbPath = Environment.GetEnvironmentVariable("QUEUE_DB_PATH")
    ?? Path.Combine(AppContext.BaseDirectory, "data", "queue.db");
Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

var schemaCandidates = new[]
{
    Environment.GetEnvironmentVariable("QUEUE_SCHEMA_PATH"),
    Path.Combine(AppContext.BaseDirectory, "db", "queue-schema.sql"),
    Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "db", "queue-schema.sql"),
    Path.Combine(Directory.GetCurrentDirectory(), "..", "db", "queue-schema.sql"),
    Path.Combine(Directory.GetCurrentDirectory(), "db", "queue-schema.sql")
};
var schemaPath = schemaCandidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));
if (schemaPath is null) throw new FileNotFoundException("queue-schema.sql not found", "queue-schema.sql");

static string Now() => DateTimeOffset.UtcNow.ToString("O");

SqliteConnection Open()
{
    var c = new SqliteConnection($"Data Source={dbPath};Cache=Shared;Pooling=True");
    c.Open();
    using var cmd = c.CreateCommand();
    cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
    cmd.ExecuteNonQuery();
    return c;
}

await using (var conn = Open())
await using (var cmd = conn.CreateCommand())
{
    cmd.CommandText = File.ReadAllText(schemaPath!);
    cmd.ExecuteNonQuery();
}

bool IsAuthorized(HttpContext ctx)
{
    var supplied = ctx.Request.Headers["X-Internal-Token"].ToString();
    if (string.IsNullOrEmpty(supplied)) return false;
    var a = Encoding.UTF8.GetBytes(supplied);
    var b = Encoding.UTF8.GetBytes(token);
    return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
}

app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/internal") && !IsAuthorized(ctx))
    {
        ctx.Response.StatusCode = 401;
        await ctx.Response.WriteAsJsonAsync(new { code = "unauthorized", message = "invalid internal token" });
        return;
    }
    await next();
});

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "queue-broker", time = Now() }));

app.MapPost("/internal/publish", (QueuePublishRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.Type) || string.IsNullOrWhiteSpace(req.DedupKey))
        return Results.BadRequest(new { code = "invalid_message", message = "type and dedupKey are required" });

    using var conn = Open();
    using var tx = conn.BeginTransaction(deferred: false);
    using var find = conn.CreateCommand();
    find.Transaction = tx;
    find.CommandText = "SELECT * FROM queue_messages WHERE dedup_key=$dedup";
    find.Parameters.AddWithValue("$dedup", req.DedupKey);
    using var reader = find.ExecuteReader();
    if (reader.Read())
    {
        var existing = MapMessage(reader);
        reader.Close();
        tx.Commit();
        return Results.Ok(new QueuePublishResponse(existing.Id, existing.Status, true));
    }
    reader.Close();

    var id = "Q-" + Guid.NewGuid().ToString("N")[..16].ToUpperInvariant();
    var now = Now();
    using var insert = conn.CreateCommand();
    insert.Transaction = tx;
    insert.CommandText = """
        INSERT INTO queue_messages
        (id,type,priority,partition_key,application_id,task_id,server_id,source_json,target_json,payload_json,
         status,attempts,max_attempts,dedup_key,available_at,created_at,updated_at)
        VALUES ($id,$type,$priority,$partition,$app,$task,$server,$source,$target,$payload,
                'queued',0,$max,$dedup,$now,$now,$now);
        """;
    insert.Parameters.AddWithValue("$id", id);
    insert.Parameters.AddWithValue("$type", req.Type);
    insert.Parameters.AddWithValue("$priority", req.Priority);
    insert.Parameters.AddWithValue("$partition", req.PartitionKey);
    insert.Parameters.AddWithValue("$app", (object?)req.ApplicationId ?? DBNull.Value);
    insert.Parameters.AddWithValue("$task", (object?)req.TaskId ?? DBNull.Value);
    insert.Parameters.AddWithValue("$server", (object?)req.ServerId ?? DBNull.Value);
    insert.Parameters.AddWithValue("$source", JsonSerializer.Serialize(req.Source));
    insert.Parameters.AddWithValue("$target", JsonSerializer.Serialize(req.Target));
    insert.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(req.Payload));
    insert.Parameters.AddWithValue("$max", Math.Max(1, req.MaxAttempts));
    insert.Parameters.AddWithValue("$dedup", req.DedupKey);
    insert.Parameters.AddWithValue("$now", now);
    insert.ExecuteNonQuery();

    using var evt = conn.CreateCommand();
    evt.Transaction = tx;
    evt.CommandText = "INSERT INTO queue_events(message_id,action,actor,detail,created_at) VALUES($id,'publish','api',$type,$now)";
    evt.Parameters.AddWithValue("$id", id);
    evt.Parameters.AddWithValue("$type", req.Type);
    evt.Parameters.AddWithValue("$now", now);
    evt.ExecuteNonQuery();
    tx.Commit();
    return Results.Ok(new QueuePublishResponse(id, "queued", false));
})
.WithName("Publish");

app.MapPost("/internal/claim", (QueueClaimRequest req) =>
{
    if (string.IsNullOrWhiteSpace(req.Consumer))
        return Results.BadRequest(new { code = "invalid_consumer", message = "consumer is required" });

    using var conn = Open();
    using var tx = conn.BeginTransaction(deferred: false);
    var now = Now();
    // Recover expired leases first.
    using (var sweep = conn.CreateCommand())
    {
        sweep.Transaction = tx;
        sweep.CommandText = """
            UPDATE queue_messages
            SET status = CASE WHEN attempts >= max_attempts THEN 'dead' ELSE 'queued' END,
                claimed_by = NULL, lease_until = NULL,
                dead_at = CASE WHEN attempts >= max_attempts THEN $now ELSE dead_at END,
                updated_at = $now
            WHERE status = 'inflight' AND lease_until IS NOT NULL AND lease_until < $now;
            """;
        sweep.Parameters.AddWithValue("$now", now);
        sweep.ExecuteNonQuery();
    }

    string? id = null;
    using (var query = conn.CreateCommand())
    {
        query.Transaction = tx;
        query.CommandText = """
            SELECT m.id
            FROM queue_messages m
            WHERE m.status='queued' AND m.available_at <= $now
              AND ($server IS NULL OR m.server_id=$server)
              AND NOT EXISTS (
                SELECT 1 FROM queue_messages x
                WHERE x.partition_key=m.partition_key AND x.status='inflight'
              )
            ORDER BY m.priority DESC, m.created_at ASC
            LIMIT 1;
            """;
        query.Parameters.AddWithValue("$now", now);
        query.Parameters.AddWithValue("$server", (object?)req.ServerId ?? DBNull.Value);
        id = query.ExecuteScalar()?.ToString();
    }

    if (id is null)
    {
        tx.Commit();
        return Results.NoContent();
    }

    var lease = DateTimeOffset.UtcNow.AddSeconds(45).ToString("O");
    using (var update = conn.CreateCommand())
    {
        update.Transaction = tx;
        update.CommandText = """
            UPDATE queue_messages
            SET status='inflight', claimed_by=$consumer, lease_until=$lease,
                attempts=attempts+1, updated_at=$now
            WHERE id=$id;
            """;
        update.Parameters.AddWithValue("$consumer", req.Consumer);
        update.Parameters.AddWithValue("$lease", lease);
        update.Parameters.AddWithValue("$now", now);
        update.Parameters.AddWithValue("$id", id);
        update.ExecuteNonQuery();
    }
    using (var evt = conn.CreateCommand())
    {
        evt.Transaction = tx;
        evt.CommandText = "INSERT INTO queue_events(message_id,action,actor,detail,created_at) VALUES($id,'claim',$actor,'lease',$now)";
        evt.Parameters.AddWithValue("$id", id);
        evt.Parameters.AddWithValue("$actor", req.Consumer);
        evt.Parameters.AddWithValue("$now", now);
        evt.ExecuteNonQuery();
    }

    using var get = conn.CreateCommand();
    get.Transaction = tx;
    get.CommandText = "SELECT * FROM queue_messages WHERE id=$id";
    get.Parameters.AddWithValue("$id", id);
    using var r = get.ExecuteReader();
    r.Read();
    var message = MapMessage(r);
    r.Close();
    tx.Commit();
    return Results.Ok(new QueueClaimResponse(req.Consumer, message));
});

app.MapPost("/internal/ack", (QueueAckRequest req) =>
{
    using var conn = Open();
    using var tx = conn.BeginTransaction(deferred: false);
    var now = Now();
    using var cmd = conn.CreateCommand();
    cmd.Transaction = tx;
    cmd.CommandText = """
        UPDATE queue_messages
        SET status='delivered', delivered_at=$now, updated_at=$now, lease_until=NULL, last_error=NULL
        WHERE id=$id AND status IN ('inflight','delivered');
        """;
    cmd.Parameters.AddWithValue("$id", req.MessageId);
    cmd.Parameters.AddWithValue("$now", now);
    var changed = cmd.ExecuteNonQuery();
    using var evt = conn.CreateCommand();
    evt.Transaction = tx;
    evt.CommandText = "INSERT INTO queue_events(message_id,action,actor,detail,created_at) VALUES($id,'ack',$actor,$detail,$now)";
    evt.Parameters.AddWithValue("$id", req.MessageId);
    evt.Parameters.AddWithValue("$actor", req.Consumer);
    evt.Parameters.AddWithValue("$detail", req.Result ?? "");
    evt.Parameters.AddWithValue("$now", now);
    evt.ExecuteNonQuery();
    tx.Commit();
    return Results.Ok(new { acknowledged = changed > 0, messageId = req.MessageId });
});

app.MapPost("/internal/nack", (QueueNackRequest req) =>
{
    using var conn = Open();
    using var tx = conn.BeginTransaction(deferred: false);
    var now = Now();
    using var get = conn.CreateCommand();
    get.Transaction = tx;
    get.CommandText = "SELECT attempts,max_attempts,status FROM queue_messages WHERE id=$id";
    get.Parameters.AddWithValue("$id", req.MessageId);
    using var r = get.ExecuteReader();
    if (!r.Read())
    {
        r.Close();
        tx.Rollback();
        return Results.NotFound(new { code = "not_found", message = "message not found" });
    }
    var attempts = r.GetInt32(0);
    var max = r.GetInt32(1);
    var status = r.GetString(2);
    r.Close();
    if (status is "delivered" or "dead")
    {
        tx.Commit();
        return Results.Ok(new { status });
    }
    if (!req.Retryable || attempts >= max)
    {
        using var dead = conn.CreateCommand();
        dead.Transaction = tx;
        dead.CommandText = "UPDATE queue_messages SET status='dead', dead_at=$now, updated_at=$now, last_error=$err, lease_until=NULL WHERE id=$id";
        dead.Parameters.AddWithValue("$now", now);
        dead.Parameters.AddWithValue("$err", req.Reason);
        dead.Parameters.AddWithValue("$id", req.MessageId);
        dead.ExecuteNonQuery();
        status = "dead";
    }
    else
    {
        var delay = Math.Min(60, Math.Max(1, (int)Math.Pow(2, Math.Min(6, attempts)))) * 1000;
        var available = DateTimeOffset.UtcNow.AddMilliseconds(delay).ToString("O");
        using var retry = conn.CreateCommand();
        retry.Transaction = tx;
        retry.CommandText = "UPDATE queue_messages SET status='queued', available_at=$avail, lease_until=NULL, last_error=$err, updated_at=$now WHERE id=$id";
        retry.Parameters.AddWithValue("$avail", available);
        retry.Parameters.AddWithValue("$err", req.Reason);
        retry.Parameters.AddWithValue("$now", now);
        retry.Parameters.AddWithValue("$id", req.MessageId);
        retry.ExecuteNonQuery();
        status = "queued";
    }
    using var evt = conn.CreateCommand();
    evt.Transaction = tx;
    evt.CommandText = "INSERT INTO queue_events(message_id,action,actor,detail,created_at) VALUES($id,'nack',$actor,$detail,$now)";
    evt.Parameters.AddWithValue("$id", req.MessageId);
    evt.Parameters.AddWithValue("$actor", req.Consumer);
    evt.Parameters.AddWithValue("$detail", req.Reason);
    evt.Parameters.AddWithValue("$now", now);
    evt.ExecuteNonQuery();
    tx.Commit();
    return Results.Ok(new { status, messageId = req.MessageId });
});

app.MapGet("/internal/stats", () =>
{
    using var conn = Open();
    var byStatus = new Dictionary<string, int>();
    var byType = new Dictionary<string, int>();
    using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "SELECT status,COUNT(*) FROM queue_messages GROUP BY status";
        using var r = cmd.ExecuteReader();
        while (r.Read()) byStatus[r.GetString(0)] = r.GetInt32(1);
    }
    using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "SELECT type,COUNT(*) FROM queue_messages GROUP BY type";
        using var r = cmd.ExecuteReader();
        while (r.Read()) byType[r.GetString(0)] = r.GetInt32(1);
    }
    int total = byStatus.Values.Sum();
    byStatus.TryGetValue("dead", out var dead);
    byStatus.TryGetValue("queued", out var queued);
    return Results.Ok(new QueueStatsDto(byStatus, byType, total, dead, queued));
});

app.MapGet("/internal/messages", (string? status, int? limit) =>
{
    using var conn = Open();
    using var cmd = conn.CreateCommand();
    cmd.CommandText = "SELECT * FROM queue_messages WHERE ($status IS NULL OR status=$status) ORDER BY created_at DESC LIMIT $limit";
    cmd.Parameters.AddWithValue("$status", (object?)status ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit ?? 100, 1, 500));
    using var r = cmd.ExecuteReader();
    var list = new List<QueueMessageDto>();
    while (r.Read()) list.Add(MapMessage(r));
    return Results.Ok(list);
});

app.MapPost("/internal/requeue/{id}", (string id) =>
{
    using var conn = Open();
    using var tx = conn.BeginTransaction(deferred: false);
    var now = Now();
    using var cmd = conn.CreateCommand();
    cmd.Transaction = tx;
    cmd.CommandText = """
        UPDATE queue_messages SET status='queued', available_at=$now, claimed_by=NULL, lease_until=NULL,
            dead_at=NULL, last_error=NULL, updated_at=$now
        WHERE id=$id AND status IN ('dead','delivered','queued','inflight');
        """;
    cmd.Parameters.AddWithValue("$now", now);
    cmd.Parameters.AddWithValue("$id", id);
    if (cmd.ExecuteNonQuery() == 0)
    {
        tx.Rollback();
        return Results.NotFound(new { code = "not_found", message = "message not found or not requeueable" });
    }
    using var get = conn.CreateCommand();
    get.Transaction = tx;
    get.CommandText = "SELECT * FROM queue_messages WHERE id=$id";
    get.Parameters.AddWithValue("$id", id);
    using var r = get.ExecuteReader();
    r.Read();
    var message = MapMessage(r);
    r.Close();
    tx.Commit();
    return Results.Ok(message);
});

app.MapGet("/internal/events", (int? limit) =>
{
    using var conn = Open();
    using var cmd = conn.CreateCommand();
    cmd.CommandText = "SELECT id,message_id,action,actor,detail,created_at FROM queue_events ORDER BY id DESC LIMIT $limit";
    cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit ?? 100, 1, 500));
    using var r = cmd.ExecuteReader();
    var list = new List<object>();
    while (r.Read())
        list.Add(new { id = r.GetInt64(0), messageId = r.GetString(1), action = r.GetString(2), actor = r.IsDBNull(3) ? null : r.GetString(3), detail = r.IsDBNull(4) ? null : r.GetString(4), createdAt = r.GetString(5) });
    return Results.Ok(list);
});

app.Logger.LogInformation("QueueBroker listening; db={DbPath}; schema={Schema}", dbPath, schemaPath);
app.Run();

static QueueMessageDto MapMessage(SqliteDataReader r) => new(
    r.GetString(r.GetOrdinal("id")),
    r.GetString(r.GetOrdinal("type")),
    r.GetInt32(r.GetOrdinal("priority")),
    r.GetString(r.GetOrdinal("partition_key")),
    r.IsDBNull(r.GetOrdinal("application_id")) ? null : r.GetString(r.GetOrdinal("application_id")),
    r.IsDBNull(r.GetOrdinal("task_id")) ? null : r.GetString(r.GetOrdinal("task_id")),
    r.IsDBNull(r.GetOrdinal("server_id")) ? null : r.GetString(r.GetOrdinal("server_id")),
    r.IsDBNull(r.GetOrdinal("source_json")) ? null : r.GetString(r.GetOrdinal("source_json")),
    r.IsDBNull(r.GetOrdinal("target_json")) ? null : r.GetString(r.GetOrdinal("target_json")),
    r.IsDBNull(r.GetOrdinal("payload_json")) ? null : r.GetString(r.GetOrdinal("payload_json")),
    r.GetString(r.GetOrdinal("status")),
    r.GetInt32(r.GetOrdinal("attempts")),
    r.GetInt32(r.GetOrdinal("max_attempts")),
    r.IsDBNull(r.GetOrdinal("last_error")) ? null : r.GetString(r.GetOrdinal("last_error")),
    r.GetString(r.GetOrdinal("created_at")),
    r.IsDBNull(r.GetOrdinal("delivered_at")) ? null : r.GetString(r.GetOrdinal("delivered_at")),
    r.IsDBNull(r.GetOrdinal("dead_at")) ? null : r.GetString(r.GetOrdinal("dead_at")));
