using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;

namespace Logistics.Api.Endpoints;

public static class AdminApplicationEndpoints
{
    private sealed record DecisionRequest(string? Reason);

    public static void MapAdminApplicationEndpoints(this WebApplication app)
    {
        app.MapGet("/api/admin/applications", async (string? status, HttpContext http, ApplicationService service, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            return Results.Ok(await service.ListAsync(string.Empty, status, admin: true, http.RequestAborted));
        });

        app.MapGet("/api/admin/applications/{id}", async (string id, HttpContext http, ApplicationService service, AdminAuthService auth) =>
        {
            await auth.RequireAsync(http, requireCsrf: false);
            return Results.Ok(await service.GetAsync(id, null, http.RequestAborted));
        });

        app.MapPost("/api/admin/applications/{id}/approve", async (
            string id, HttpContext http, DispatchService dispatch, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            var body = await BodyReader.ReadAsync<DecisionRequest>(http);
            return Results.Ok(await dispatch.ApproveApplicationAsync(id, admin.Username, body?.Reason,
                http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted));
        });

        app.MapPost("/api/admin/applications/{id}/reject", async (
            string id, DecisionRequest? body, HttpContext http, DispatchService dispatch, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            var reason = body?.Reason;
            if (string.IsNullOrWhiteSpace(reason))
                throw new ApiException(400, "validation_error", "拒绝原因 reason 必填。");
            return Results.Ok(await dispatch.RejectApplicationAsync(id, admin.Username, reason,
                http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted));
        });

        app.MapPost("/api/admin/applications/{id}/dispatch", async (
            string id, HttpContext http, DispatchService dispatch, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            var outcome = await dispatch.TryDispatchAsync(id, admin.Username, explicitRequest: true,
                http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted);
            if (!outcome.Dispatched)
                throw new ApiException(409, outcome.ErrorCode ?? "dispatch_failed", outcome.ErrorMessage ?? "下发失败。");
            return Results.Ok(await dispatch.GetApplicationAsync(id, http.RequestAborted));
        });

        app.MapPost("/api/admin/applications/{id}/force-terminate", async (
            string id, DecisionRequest? body, HttpContext http, DispatchService dispatch, AdminAuthService auth) =>
        {
            var admin = await auth.RequireAsync(http, requireCsrf: true);
            var reason = body?.Reason;
            if (string.IsNullOrWhiteSpace(reason))
                throw new ApiException(400, "validation_error", "终止原因 reason 必填。");
            return Results.Ok(await dispatch.ForceTerminateAsync(id, admin.Username, reason,
                http.Connection.RemoteIpAddress?.ToString(), http.RequestAborted));
        });
    }
}
