using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;

namespace Logistics.Api.Endpoints;

public static class ItemEndpoints
{
    private sealed record FilterRequest(string? Action, string? Note);

    public static void MapItemEndpoints(this WebApplication app)
    {
        app.MapGet("/api/items", async (Db db, CancellationToken cancellationToken) =>
        {
            await using var connection = await db.OpenAsync(cancellationToken);
            var items = new List<ItemDto>();
            await using (var command = DbUtil.Command(connection,
                """
                SELECT i.item_key, i.namespace_id, i.display_name, i.category,
                       CASE WHEN o.action='allow' THEN 1 WHEN o.action='deny' THEN 0 ELSE i.base_obtainable END AS effective
                FROM items i
                LEFT JOIN item_filter_overrides o ON o.item_key=i.item_key
                WHERE (CASE WHEN o.action='allow' THEN 1 WHEN o.action='deny' THEN 0 ELSE i.base_obtainable END) = 1
                ORDER BY i.category, i.item_key
                """))
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                    items.Add(new ItemDto(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), true));
            }

            var categories = items.Select(x => x.Category).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var revisionValue = await DbUtil.ScalarAsync(connection, "SELECT value FROM app_settings WHERE key='items_source_revision'");
            var sourceUrl = Environment.GetEnvironmentVariable("ITEM_SOURCE_URL");
            if (string.IsNullOrWhiteSpace(sourceUrl)) sourceUrl = "https://minecraft.wiki/w/Item";
            var sourceRevision = Environment.GetEnvironmentVariable("ITEM_SOURCE_REVISION")
                                 ?? revisionValue as string ?? "builtin-2026-02";
            return Results.Ok(new ItemCatalogResponse(items, categories, items.Count, sourceUrl, sourceRevision));
        });

        app.MapGet("/api/admin/items", async (HttpContext http, Db db, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            return Results.Ok(await LoadAdminItemsAsync(connection, http.RequestAborted));
        });

        app.MapPatch("/api/admin/items/{id}/filter", async (
            string id, HttpContext http, Db db, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            var body = await BodyReader.ReadAsync<FilterRequest>(http);
            if (body is null || body.Action is not ("allow" or "deny"))
                throw new ApiException(400, "validation_error", "action 必须是 allow 或 deny。");
            if (body.Action == "deny" && string.Equals(id, "end_portal_frame", StringComparison.OrdinalIgnoreCase))
                throw new ApiException(400, "item_not_filterable", "末地传送门框架不允许被过滤。");

            await using var connection = await db.OpenAsync(http.RequestAborted);
            var exists = await DbUtil.ScalarAsync(connection, "SELECT item_key FROM items WHERE item_key=$id", null, ("$id", id));
            if (exists is null) throw new ApiException(404, "item_not_found", "物品不存在。");

            await using var transaction = connection.BeginTransaction();
            await DbUtil.ExecuteAsync(connection,
                """
                INSERT INTO item_filter_overrides(item_key, action, note, actor, updated_at)
                VALUES($id,$action,$note,$actor,$now)
                ON CONFLICT(item_key) DO UPDATE SET action=excluded.action, note=excluded.note,
                    actor=excluded.actor, updated_at=excluded.updated_at
                """,
                transaction,
                ("$id", id), ("$action", body.Action), ("$note", body.Note), ("$actor", admin.Username), ("$now", Clock.Now));
            await ApplicationReader.WriteAuditAsync(connection, transaction, "admin", admin.Username, "item.filter",
                "item", id, new { action = body.Action, note = body.Note },
                http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            await transaction.CommitAsync(http.RequestAborted);

            var items = await LoadAdminItemsAsync(connection, http.RequestAborted);
            return Results.Ok(items.First(x => string.Equals(x.Id, id, StringComparison.Ordinal)));
        });
    }

    private static async Task<List<AdminItemView>> LoadAdminItemsAsync(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var items = new List<AdminItemView>();
        await using var command = DbUtil.Command(connection,
            """
            SELECT i.item_key, i.namespace_id, i.display_name, i.category, i.base_obtainable, i.filter_reason,
                   o.action, o.note,
                   CASE WHEN o.action='allow' THEN 1 WHEN o.action='deny' THEN 0 ELSE i.base_obtainable END AS effective
            FROM items i
            LEFT JOIN item_filter_overrides o ON o.item_key=i.item_key
            ORDER BY i.category, i.item_key
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(new AdminItemView(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetInt32(8) == 1, reader.GetInt32(4) == 1,
                reader.GetNullableString(7) ?? reader.GetNullableString(5),
                reader.GetNullableString(6), reader.GetNullableString(7)));
        }
        return items;
    }

    private sealed record AdminItemView(
        string Id,
        string NamespaceId,
        string DisplayName,
        string Category,
        bool Obtainable,
        bool BaseObtainable,
        string? FilterReason,
        string? FilterAction,
        string? FilterNote);
}
