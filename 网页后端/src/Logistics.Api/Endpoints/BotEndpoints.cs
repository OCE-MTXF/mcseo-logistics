using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;

namespace Logistics.Api.Endpoints;

public static class BotEndpoints
{
    public static void MapBotEndpoints(this WebApplication app)
    {
        app.MapGet("/api/bot/tasks/next", async (HttpContext http, BotAuthService auth, BotTaskService tasks) =>
        {
            var bot = await auth.RequireAsync(http);
            var task = await tasks.GetNextAsync(bot, http.RequestAborted);
            return task is null ? Results.NoContent() : Results.Ok(task);
        });

        app.MapGet("/api/bot/tasks/{id}", async (string id, HttpContext http, BotAuthService auth, BotTaskService tasks) =>
        {
            var bot = await auth.RequireAsync(http);
            return Results.Ok(await tasks.GetTaskAsync(id, bot, http.RequestAborted));
        });

        app.MapPost("/api/bot/tasks/{taskId}/status", async (
            string taskId, BotStatusRequest request, HttpContext http, BotAuthService auth, BotTaskService tasks) =>
        {
            var bot = await auth.RequireAsync(http);
            return Results.Ok(await tasks.UpdateStatusAsync(taskId, request, bot, http.RequestAborted));
        });

        app.MapPost("/api/bot/target-ack", async (
            BotTargetAckRequest request, HttpContext http, BotAuthService auth, DispatchService dispatch) =>
        {
            var bot = await auth.RequireAsync(http);
            if (string.IsNullOrWhiteSpace(request.ChangeId))
                throw new ApiException(400, "validation_error", "changeId 不能为空。");
            return Results.Ok(await dispatch.HandleTargetAckAsync(request.ChangeId, request.Accepted, request.Reason,
                bot.ServerId, http.RequestAborted));
        });

        app.MapPost("/api/bot/stop-report", async (
            BotStopReportRequest body, HttpContext http, BotAuthService auth, Db db, DispatchService dispatch) =>
        {
            var bot = await auth.RequireAsync(http);
            var applicationId = http.Request.Query["applicationId"].ToString();
            if (string.IsNullOrWhiteSpace(applicationId)) applicationId = http.Request.Query["appId"].ToString();
            if (string.IsNullOrWhiteSpace(applicationId))
            {
                await using var connection = await db.OpenAsync(http.RequestAborted);
                var value = await DbUtil.ScalarAsync(connection,
                    "SELECT id FROM applications WHERE status='terminating' ORDER BY updated_at DESC LIMIT 1");
                applicationId = value as string;
            }
            if (string.IsNullOrWhiteSpace(applicationId))
                throw new ApiException(404, "application_not_found", "没有处于 terminating 的申请。");
            return Results.Ok(await dispatch.HandleStopReportAsync(applicationId, body, bot.ServerId, http.RequestAborted));
        });

        app.MapPost("/api/bot/recovery/{taskId}/complete", async (
            string taskId, RecoveryCompleteRequest request, HttpContext http, BotAuthService auth, RecoveryService recovery) =>
        {
            var bot = await auth.RequireAsync(http);
            return Results.Ok(await recovery.CompleteAsync(taskId, request, bot.ServerId, http.RequestAborted));
        });
    }
}
