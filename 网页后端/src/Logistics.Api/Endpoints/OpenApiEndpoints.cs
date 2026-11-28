using System.Security.Cryptography;
using System.Text;
using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Logistics.Api.Endpoints;

public static class OpenApiEndpoints
{
    private const string BarrelColumns = """
        server_id, channel_id, dimension, x, y, z, container_type,
        item_kinds, total_quantity, has_different_items, last_scan_id, updated_at
        """;
    private const string PageOrder = "channel_id, dimension, x, y, z, server_id";

    private sealed record OpenApiItem(string ItemId, long Quantity, bool HasDifferentItems);
    private sealed record OpenBarrel(
        string ServerId, string ChannelId, string Dimension, int X, int Y, int Z, string ContainerType,
        long ItemKinds, long TotalQuantity, bool HasDifferentItems, string LastScanId, string UpdatedAt,
        List<OpenApiItem>? Items);

    public static void MapOpenApiEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/open/v1");

        group.MapGet("/channels", async (HttpContext http, Db db) =>
        {
            RequireKey(http);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            var result = new List<object>();
            await using var command = DbUtil.Command(connection,
                """
                SELECT server_id, channel_id, dimension, COUNT(*) AS container_count,
                       COALESCE(SUM(item_kinds), 0) AS item_kinds,
                       COALESCE(SUM(total_quantity), 0) AS total_quantity,
                       COALESCE(SUM(has_different_items), 0) AS mixed_containers,
                       MAX(updated_at) AS updated_at
                FROM channel_containers
                GROUP BY server_id, channel_id, dimension
                ORDER BY server_id, channel_id, dimension
                """);
            await using var reader = await command.ExecuteReaderAsync(http.RequestAborted);
            while (await reader.ReadAsync(http.RequestAborted))
            {
                result.Add(new
                {
                    serverId = reader.GetString(0),
                    channelId = reader.GetString(1),
                    dimension = reader.GetString(2),
                    containerCount = reader.GetInt64(3),
                    itemKinds = reader.GetInt64(4),
                    totalQuantity = reader.GetInt64(5),
                    mixedContainers = reader.GetInt64(6),
                    updatedAt = reader.GetNullableString(7)
                });
            }
            return Results.Ok(new { channels = result });
        });

        group.MapGet("/barrels", async (
            string? serverId, string? channelId, string? dimension, string? containerType,
            bool? includeItems, int? limit, int? offset, HttpContext http, Db db) =>
        {
            RequireKey(http);
            var take = Math.Clamp(limit ?? 100, 1, 500);
            var skip = Math.Max(offset ?? 0, 0);
            var token = http.RequestAborted;
            await using var connection = await db.OpenAsync(token);
            // Use one WAL snapshot for the count, page and item details.
            await using var transaction = connection.BeginTransaction(deferred: true);
            var filters = new BarrelFilters();
            filters.Add("server_id", "$server", serverId);
            filters.Add("channel_id", "$channel", channelId);
            filters.Add("dimension", "$dimension", dimension);
            filters.Add("container_type", "$containerType", containerType);
            await using var count = DbUtil.Command(connection,
                $"SELECT COUNT(*) FROM channel_containers{filters.Where}", transaction, filters.Parameters.ToArray());
            var total = Convert.ToInt64(await count.ExecuteScalarAsync(token));
            List<OpenBarrel> barrels = [];
            if (skip < total)
            {
                filters.Parameters.Add(("$limit", take));
                filters.Parameters.Add(("$offset", skip));
                barrels = await LoadBarrelsAsync(connection, transaction, filters,
                    $"ORDER BY {PageOrder} LIMIT $limit OFFSET $offset", includeItems ?? true, token);
            }
            await transaction.CommitAsync(token);
            return Results.Ok(new { total, limit = take, offset = skip, barrels });
        });

        group.MapGet("/barrels/{serverId}/{x:int}/{y:int}/{z:int}", async (
            string serverId, int x, int y, int z, string? channelId, string? dimension,
            HttpContext http, Db db) =>
        {
            RequireKey(http);
            var token = http.RequestAborted;
            await using var connection = await db.OpenAsync(token);
            var filters = new BarrelFilters();
            filters.Add("server_id", "$server", serverId);
            filters.Add("x", "$x", x);
            filters.Add("y", "$y", y);
            filters.Add("z", "$z", z);
            filters.Add("channel_id", "$channel", string.IsNullOrWhiteSpace(channelId) ? null : channelId);
            filters.Add("dimension", "$dimension", string.IsNullOrWhiteSpace(dimension) ? null : dimension);
            var barrels = await LoadBarrelsAsync(connection, null, filters,
                "ORDER BY updated_at DESC, channel_id, dimension LIMIT 1", true, token);
            if (barrels.Count == 0) throw new ApiException(404, "barrel_not_found", "木桶不存在或尚未被扫描。");
            return Results.Ok(barrels[0]);
        });

        group.MapGet("/summary", async (HttpContext http, Db db) =>
        {
            RequireKey(http);
            var token = http.RequestAborted;
            await using var connection = await db.OpenAsync(token);
            await using var command = DbUtil.Command(connection,
                """
                SELECT COUNT(*), COUNT(CASE WHEN has_different_items=1 THEN 1 END),
                       (SELECT COALESCE(SUM(quantity), 0) FROM channel_container_items)
                FROM channel_containers
                """);
            await using var reader = await command.ExecuteReaderAsync(token);
            await reader.ReadAsync(token);
            return Results.Ok(new
            {
                barrelCount = reader.GetInt64(0), mixedBarrelCount = reader.GetInt64(1), itemQuantity = reader.GetInt64(2)
            });
        });
    }

    private static async Task<List<OpenBarrel>> LoadBarrelsAsync(
        SqliteConnection connection, SqliteTransaction? transaction, BarrelFilters filters,
        string orderAndLimit, bool withItems, CancellationToken cancellationToken)
    {
        var page = $"SELECT {BarrelColumns} FROM channel_containers{filters.Where} {orderAndLimit}";
        // LIMIT/OFFSET applies to containers, not item rows. Join only the selected keys.
        var sql = withItems
            ? $"""
                WITH page AS MATERIALIZED ({page})
                SELECT p.*, i.item_id, i.quantity, i.has_different_items
                FROM page p
                LEFT JOIN channel_container_items i USING (server_id, channel_id, dimension, x, y, z)
                ORDER BY p.channel_id, p.dimension, p.x, p.y, p.z, p.server_id, i.item_id
                """
            : page;
        await using var command = DbUtil.Command(connection, sql, transaction, filters.Parameters.ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<OpenBarrel>();
        OpenBarrel? current = null;
        while (await reader.ReadAsync(cancellationToken))
        {
            var serverId = reader.GetString(0);
            var channelId = reader.GetString(1);
            var dimension = reader.GetString(2);
            var x = reader.GetInt32(3);
            var y = reader.GetInt32(4);
            var z = reader.GetInt32(5);
            if (current is null || current.ServerId != serverId || current.ChannelId != channelId ||
                current.Dimension != dimension || current.X != x || current.Y != y || current.Z != z)
            {
                current = new OpenBarrel(serverId, channelId, dimension, x, y, z,
                    reader.GetString(6), reader.GetInt64(7), reader.GetInt64(8), reader.GetInt64(9) != 0,
                    reader.GetString(10), reader.GetString(11), withItems ? [] : null);
                result.Add(current);
            }
            if (withItems && !reader.IsDBNull(12))
                current.Items!.Add(new OpenApiItem(reader.GetString(12), reader.GetInt64(13), reader.GetInt64(14) != 0));
        }
        return result;
    }

    private sealed class BarrelFilters
    {
        private readonly List<string> _conditions = [];
        public List<(string Name, object? Value)> Parameters { get; } = [];
        public string Where => _conditions.Count == 0 ? "" : " WHERE " + string.Join(" AND ", _conditions);

        // Column and parameter names are literals at all call sites; bind client values separately.
        public void Add(string column, string parameter, object? value)
        {
            if (value is null) return;
            _conditions.Add($"{column}={parameter}");
            Parameters.Add((parameter, value));
        }
    }

    private static void RequireKey(HttpContext http)
    {
        var expected = Environment.GetEnvironmentVariable("OPEN_API_KEY");
        if (string.IsNullOrWhiteSpace(expected)) return;
        var supplied = http.Request.Headers["X-Open-Api-Key"].ToString();
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var suppliedBytes = Encoding.UTF8.GetBytes(supplied);
        if (expectedBytes.Length != suppliedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes))
        {
            throw new ApiException(401, "invalid_open_api_key", "开放 API key 无效。");
        }
    }
}
