using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;

namespace Logistics.Api.Endpoints;

public static class AdminChangeEndpoints
{
    private sealed record DecisionRequest(string? Reason);

    public static void MapAdminChangeEndpoints(this WebApplication app)
    {
        app.MapGet("/api/admin/changes", async (string? status, HttpContext http, DispatchService dispatch, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            return Results.Ok(await dispatch.ListChangesAsync(status, http.RequestAborted));
        });

        app.MapPost("/api/admin/changes/{id}/approve", async (
            string id, HttpContext http, DispatchService dispatch, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            return Results.Ok(await dispatch.ApproveChangeAsync(id, admin.Username,
                http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted));
        });

        app.MapPost("/api/admin/changes/{id}/reject", async (
            string id, DecisionRequest? body, HttpContext http, DispatchService dispatch, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            return Results.Ok(await dispatch.RejectChangeAsync(id, admin.Username, body?.Reason,
                http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted));
        });

        app.MapGet("/api/admin/terminations", async (string? status, HttpContext http, DispatchService dispatch, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            return Results.Ok(await dispatch.ListTerminationsAsync(status, http.RequestAborted));
        });

        app.MapPost("/api/admin/terminations/{id}/approve", async (
            string id, HttpContext http, DispatchService dispatch, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            var body = await BodyReader.ReadAsync<DecisionRequest>(http);
            return Results.Ok(await dispatch.ApproveTerminationAsync(id, admin.Username, body?.Reason,
                http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted));
        });

        app.MapPost("/api/admin/terminations/{id}/reject", async (
            string id, DecisionRequest? body, HttpContext http, DispatchService dispatch, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            return Results.Ok(await dispatch.RejectTerminationAsync(id, admin.Username, body?.Reason,
                http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted));
        });
    }
}
