using System.Security.Cryptography;
using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;

namespace Logistics.Api.Endpoints;

public static class AdminServerEndpoints
{
    private sealed record ParseRequest(string? Dimension, int X, int Y, int Z, int Radius);

    public static void MapAdminServerEndpoints(this WebApplication app)
    {
        app.MapGet("/api/admin/servers", async (HttpContext http, Db db, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            var servers = new List<GameServerDto>();
            await using var command = DbUtil.Command(connection,
                """
                SELECT gs.id, gs.display_name, gs.status, gs.last_seen_at,
                       (SELECT k.key_prefix FROM server_keys k WHERE k.server_id=gs.id AND k.active=1
                        ORDER BY k.created_at DESC LIMIT 1) AS key_prefix,
                       CASE WHEN EXISTS(SELECT 1 FROM server_keys k2 WHERE k2.server_id=gs.id AND k2.active=1)
                            THEN 'active' ELSE 'missing' END AS key_status
                FROM game_servers gs ORDER BY gs.created_at
                """);
            await using var reader = await command.ExecuteReaderAsync(http.RequestAborted);
            while (await reader.ReadAsync(http.RequestAborted))
            {
                servers.Add(new GameServerDto(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetNullableString(3), reader.GetNullableString(4), reader.GetNullableString(5)));
            }
            return Results.Ok(servers);
        });

        app.MapPost("/api/admin/servers/{id}/parse", async (
            string id, ParseRequest? body, HttpContext http, Db db, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            if (body is null || string.IsNullOrWhiteSpace(body.Dimension))
                throw new ApiException(400, "validation_error", "dimension 不能为空。");
            if (body.Radius <= 0 || body.Radius > 256)
                throw new ApiException(400, "validation_error", "radius 必须在 1 到 256 之间。");

            await using var connection = await db.OpenAsync(http.RequestAborted);
            var exists = await DbUtil.ScalarAsync(connection, "SELECT id FROM game_servers WHERE id=$id", null, ("$id", id));
            if (exists is null) throw new ApiException(404, "server_not_found", "游戏服务器不存在。");

            var commandId = Ids.New("CMD");
            var payload = AppJson.Serialize(new { dimension = body.Dimension, x = body.X, y = body.Y, z = body.Z, radius = body.Radius });
            await DbUtil.ExecuteAsync(connection,
                """
                INSERT INTO game_server_commands(id, server_id, type, payload_json, status, progress_json, result_json,
                    created_by, created_at, claimed_at, completed_at)
                VALUES($id,$server,'parse_area',$payload,'pending',NULL,NULL,$admin,$now,NULL,NULL)
                """,
                null,
                ("$id", commandId), ("$server", id), ("$payload", payload), ("$admin", admin.Username), ("$now", Clock.Now));
            await ApplicationReader.WriteAuditAsync(connection, null, "admin", admin.Username, "server.parse",
                "game_server", id, new { commandId, body.Dimension, body.X, body.Y, body.Z, body.Radius },
                http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            return Results.Ok(new GameCommandDto(commandId, "parse_area", payload, Clock.Now));
        });

        app.MapGet("/api/admin/channel-containers", async (
            string? serverId, string? channelId, HttpContext http, Db db, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            var result = new List<ChannelContainerDto>();
            await using var command = DbUtil.Command(connection,
                """
                SELECT server_id, channel_id, dimension, x, y, z, container_type,
                       item_kinds, total_quantity, has_different_items, last_scan_id, updated_at
                FROM channel_containers
                WHERE ($server IS NULL OR server_id=$server)
                  AND ($channel IS NULL OR channel_id=$channel)
                ORDER BY channel_id, updated_at DESC, x, y, z
                LIMIT 1000
                """, null,
                ("$server", (object?)serverId ?? DBNull.Value),
                ("$channel", (object?)channelId ?? DBNull.Value));
            await using var reader = await command.ExecuteReaderAsync(http.RequestAborted);
            while (await reader.ReadAsync(http.RequestAborted))
            {
                result.Add(new ChannelContainerDto(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetInt32(3), reader.GetInt32(4), reader.GetInt32(5), reader.GetString(6),
                    reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9) != 0,
                    reader.GetString(10), reader.GetString(11)));
            }
            return Results.Ok(result);
        });

        app.MapGet("/api/admin/channel-scans", async (
            string? serverId, string? channelId, int? limit, HttpContext http, Db db, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            var result = new List<object>();
            await using var command = DbUtil.Command(connection,
                """
                SELECT id, server_id, scan_id, channel_id, dimension, container_count, record_count,
                       mixed_container_count, captured_at, created_at
                FROM channel_scan_runs
                WHERE ($server IS NULL OR server_id=$server)
                  AND ($channel IS NULL OR channel_id=$channel)
                ORDER BY id DESC LIMIT $limit
                """, null,
                ("$server", (object?)serverId ?? DBNull.Value),
                ("$channel", (object?)channelId ?? DBNull.Value),
                ("$limit", Math.Clamp(limit ?? 100, 1, 500)));
            await using var reader = await command.ExecuteReaderAsync(http.RequestAborted);
            while (await reader.ReadAsync(http.RequestAborted))
            {
                result.Add(new
                {
                    id = reader.GetInt64(0),
                    serverId = reader.GetString(1),
                    scanId = reader.GetString(2),
                    channelId = reader.GetString(3),
                    dimension = reader.GetString(4),
                    containerCount = reader.GetInt32(5),
                    recordCount = reader.GetInt32(6),
                    mixedContainerCount = reader.GetInt32(7),
                    capturedAt = reader.GetNullableString(8),
                    createdAt = reader.GetString(9)
                });
            }
            return Results.Ok(result);
        });

        app.MapPost("/api/admin/servers/{id}/rotate-key", async (
            string id, HttpContext http, Db db, ServerKeyStore keyStore, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            var exists = await DbUtil.ScalarAsync(connection, "SELECT id FROM game_servers WHERE id=$id", null, ("$id", id));
            if (exists is null) throw new ApiException(404, "server_not_found", "游戏服务器不存在。");

            var newKey = "gsk_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            var prefix = newKey[..12];
            var now = Clock.Now;
            await using var transaction = connection.BeginTransaction();
            await DbUtil.ExecuteAsync(connection,
                "UPDATE server_keys SET active=0, revoked_at=$now WHERE server_id=$server AND active=1",
                transaction, ("$now", now), ("$server", id));
            await DbUtil.ExecuteAsync(connection,
                """
                INSERT INTO server_keys(id, server_id, key_hash, key_prefix, active, created_at, revoked_at)
                VALUES($id,$server,$hash,$prefix,1,$now,NULL)
                """,
                transaction,
                ("$id", Ids.New("KEY")), ("$server", id), ("$hash", Hashing.Sha256Hex(newKey)),
                ("$prefix", prefix), ("$now", now));
            await ApplicationReader.WriteAuditAsync(connection, transaction, "admin", admin.Username, "server.rotate-key",
                "game_server", id, new { prefix }, http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            await transaction.CommitAsync(http.RequestAborted);
            keyStore.Set(id, newKey);

            return Results.Ok(new { serverId = id, key = newKey, keyPrefix = prefix });
        });
    }
}
