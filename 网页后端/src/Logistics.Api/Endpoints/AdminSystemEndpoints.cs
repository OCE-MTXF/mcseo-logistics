using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;

namespace Logistics.Api.Endpoints;

public static class AdminSystemEndpoints
{
    public static void MapAdminSystemEndpoints(this WebApplication app)
    {
        app.MapGet("/api/health", async (Db db, CancellationToken cancellationToken) =>
        {
            await using var connection = await db.OpenAsync(cancellationToken);
            await using var command = DbUtil.Command(connection, "SELECT 1");
            await command.ExecuteScalarAsync(cancellationToken);
            return Results.Ok(new { status = "ok", service = "logistics-api", time = Clock.Now });
        });

        app.MapGet("/api/admin/queue", async (HttpContext http, QueueClient queue, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            var stats = await queue.StatsAsync(http.RequestAborted) ?? EmptyStats();
            var messages = await queue.MessagesAsync(null, 100, http.RequestAborted);
            return Results.Ok(new { stats, messages });
        });

        app.MapGet("/api/admin/queue/messages", async (string? status, HttpContext http, QueueClient queue, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            return Results.Ok(await queue.MessagesAsync(status, 100, http.RequestAborted));
        });

        app.MapPost("/api/admin/queue/{id}/requeue", async (string id, HttpContext http, QueueClient queue, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: true);
            var message = await queue.RequeueAsync(id, http.RequestAborted);
            if (message is null) throw new ApiException(404, "queue_message_not_found", "队列消息不存在。");
            return Results.Ok(message);
        });

        app.MapGet("/api/admin/events", async (HttpContext http, Db db, QueueClient queue, AdminAuthService auth) =>
        {
            var identity = await auth.AuthenticateAsync(http);
            if (identity is null)
                throw new ApiException(401, "unauthorized", "管理员未登录。");

            http.Response.ContentType = "text/event-stream; charset=utf-8";
            http.Response.Headers.CacheControl = "no-cache";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            await http.Response.StartAsync(http.RequestAborted);

            try
            {
                while (!http.RequestAborted.IsCancellationRequested)
                {
                    var stats = await queue.StatsAsync(http.RequestAborted) ?? EmptyStats();
                    int alertCount;
                    List<object> servers;
                    await using (var connection = await db.OpenAsync(http.RequestAborted))
                    {
                        alertCount = Convert.ToInt32(await DbUtil.ScalarAsync(connection,
                            "SELECT COUNT(1) FROM alerts WHERE acknowledged=0", null));
                        servers = new List<object>();
                        await using var command = DbUtil.Command(connection,
                            "SELECT id, status, last_seen_at FROM game_servers ORDER BY id");
                        await using var reader = await command.ExecuteReaderAsync(http.RequestAborted);
                        while (await reader.ReadAsync(http.RequestAborted))
                            servers.Add(new { id = reader.GetString(0), status = reader.GetString(1), lastSeenAt = reader.GetNullableString(2) });
                    }

                    var data = AppJson.Serialize(new { stats, alerts = alertCount, servers, at = Clock.Now });
                    await http.Response.WriteAsync($"event: stats\ndata: {data}\n\n", http.RequestAborted);
                    await http.Response.Body.FlushAsync(http.RequestAborted);
                    await Task.Delay(2000, http.RequestAborted);
                }
            }
            catch (OperationCanceledException)
            {
                // Client closed the SSE connection.
            }
        });

        app.MapGet("/api/admin/audits", async (int? limit, HttpContext http, Db db, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            var take = Math.Clamp(limit ?? 100, 1, 500);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            var result = new List<object>();
            await using var command = DbUtil.Command(connection,
                """
                SELECT id, actor_type, actor_id, action, subject_type, subject_id, details_json, ip, created_at
                FROM audit_logs ORDER BY id DESC LIMIT $limit
                """, null, ("$limit", take));
            await using var reader = await command.ExecuteReaderAsync(http.RequestAborted);
            while (await reader.ReadAsync(http.RequestAborted))
            {
                result.Add(new
                {
                    id = reader.GetInt64(0),
                    actorType = reader.GetString(1),
                    actorId = reader.GetString(2),
                    action = reader.GetString(3),
                    subjectType = reader.GetNullableString(4),
                    subjectId = reader.GetNullableString(5),
                    detailsJson = reader.GetNullableString(6),
                    ip = reader.GetNullableString(7),
                    createdAt = reader.GetString(8)
                });
            }
            return Results.Ok(result);
        });

        app.MapGet("/api/admin/alerts", async (bool? acknowledged, HttpContext http, Db db, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            var result = new List<AlertDto>();
            var sql = acknowledged.HasValue
                ? "SELECT id,level,code,message,application_id,task_id,acknowledged,created_at FROM alerts WHERE acknowledged=$ack ORDER BY id DESC LIMIT 500"
                : "SELECT id,level,code,message,application_id,task_id,acknowledged,created_at FROM alerts ORDER BY id DESC LIMIT 500";
            await using var command = acknowledged.HasValue
                ? DbUtil.Command(connection, sql, null, ("$ack", acknowledged.Value ? 1 : 0))
                : DbUtil.Command(connection, sql);
            await using var reader = await command.ExecuteReaderAsync(http.RequestAborted);
            while (await reader.ReadAsync(http.RequestAborted))
            {
                result.Add(new AlertDto(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetNullableString(4), reader.GetNullableString(5), reader.GetInt32(6) != 0, reader.GetString(7)));
            }
            return Results.Ok(result);
        });
    }

    private static QueueStatsDto EmptyStats() => new(
        new Dictionary<string, int>(),
        new Dictionary<string, int>(),
        0, 0, 0);
}
