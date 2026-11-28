using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;

namespace Logistics.Api.Endpoints;

public static class AdminInventoryEndpoints
{
    private sealed record ResolveRequest(string? Resolution, string? Note);

    public static void MapAdminInventoryEndpoints(this WebApplication app)
    {
        app.MapGet("/api/admin/storage", async (HttpContext http, Db db, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            var items = new List<object>();
            await using var command = DbUtil.Command(connection,
                """
                SELECT s.server_id, s.dimension, s.x, s.y, s.z, s.container_type, s.item_id,
                       COALESCE(i.display_name, s.item_id) AS item_display_name,
                       s.reported_qty, s.available_qty, s.frozen_qty, s.discrepancy_qty, s.version, s.updated_at
                FROM inventory_stock s
                LEFT JOIN items i ON i.item_key = s.item_id
                ORDER BY s.server_id, s.dimension, s.x, s.y, s.z, s.container_type, s.item_id
                """);
            await using var reader = await command.ExecuteReaderAsync(http.RequestAborted);
            while (await reader.ReadAsync(http.RequestAborted))
            {
                items.Add(new
                {
                    serverId = reader.GetString(0),
                    dimension = reader.GetString(1),
                    x = reader.GetInt32(2),
                    y = reader.GetInt32(3),
                    z = reader.GetInt32(4),
                    containerType = reader.GetString(5),
                    itemId = reader.GetString(6),
                    itemDisplayName = reader.GetString(7),
                    reportedQty = reader.GetInt32(8),
                    availableQty = reader.GetInt32(9),
                    frozenQty = reader.GetInt32(10),
                    discrepancyQty = reader.GetInt32(11),
                    version = reader.GetInt32(12),
                    updatedAt = reader.GetString(13)
                });
            }
            return Results.Ok(items);
        });

        app.MapGet("/api/admin/recoveries", async (string? status, HttpContext http, RecoveryService recovery, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            return Results.Ok(await recovery.ListRecoveriesAsync(status, http.RequestAborted));
        });

        app.MapPost("/api/admin/recoveries/{id}/retry", async (
            string id, HttpContext http, RecoveryService recovery, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            return Results.Ok(await recovery.RetryAsync(id, admin.Username, http.RequestAborted));
        });

        app.MapGet("/api/admin/discrepancies", async (string? status, HttpContext http, RecoveryService recovery, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            return Results.Ok(await recovery.ListDiscrepanciesAsync(status, http.RequestAborted));
        });

        app.MapPost("/api/admin/discrepancies/{id}/resolve", async (
            string id, ResolveRequest? body, HttpContext http, RecoveryService recovery, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            if (body is null || string.IsNullOrWhiteSpace(body.Resolution))
                throw new ApiException(400, "validation_error", "resolution 必填。");
            return Results.Ok(await recovery.ResolveDiscrepancyAsync(id, body.Resolution, body.Note,
                admin.Username, http.RequestAborted));
        });
    }
}
