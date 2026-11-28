using System.Text.Json;
using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Contracts;
using Microsoft.Data.Sqlite;

namespace Logistics.Api.Services;

public sealed class BotTaskService
{
    private readonly Db _db;
    private readonly InventoryService _inventory;
    private readonly QueueClient _queue;

    public BotTaskService(Db db, InventoryService inventory, QueueClient queue)
    {
        _db = db;
        _inventory = inventory;
        _queue = queue;
    }

    public async Task<BotTaskDto?> GetNextAsync(BotIdentity bot, CancellationToken cancellationToken = default)
    {
        var claimed = await _queue.ClaimAsync(bot.ServerId, bot.ServerId, cancellationToken);
        if (claimed is null) return null;
        var message = claimed.Message;

        await using var connection = await _db.OpenAsync(cancellationToken);
        var app = message.ApplicationId is null
            ? null
            : await ApplicationReader.LoadAsync(connection, message.ApplicationId, null, cancellationToken);

        if (message.Type == QueueTypes.Transport)
        {
            var taskId = message.TaskId ?? GetPayloadString(message.PayloadJson, "taskId");
            if (taskId is null)
            {
                await SafeNackAsync(message.Id, bot.ServerId, "transport 消息缺少 taskId", false, cancellationToken);
                return null;
            }

            var task = await TaskReader.LoadDeliveryAsync(connection, taskId, null, cancellationToken);
            if (task is null)
            {
                await SafeNackAsync(message.Id, bot.ServerId, "delivery_task 不存在", false, cancellationToken);
                return null;
            }
            if (!string.Equals(ApplicationReader.Location(task.SourceJson, "source").ServerId, bot.ServerId, StringComparison.OrdinalIgnoreCase))
            {
                await SafeNackAsync(message.Id, bot.ServerId, "server mismatch", false, cancellationToken);
                return null;
            }

            if (task.Status == "queued")
            {
                await using var transaction = connection.BeginTransaction(deferred: false);
                await DbUtil.ExecuteAsync(connection,
                    "UPDATE delivery_tasks SET status='claimed', claimed_at=$now, updated_at=$now WHERE id=$id AND status='queued'",
                    transaction, ("$now", Clock.Now), ("$id", task.Id));
                if (app is not null && app.Status == ApplicationStatus.Dispatched)
                {
                    await DbUtil.ExecuteAsync(connection,
                        "UPDATE applications SET status='executing', version=version+1, updated_at=$now WHERE id=$id",
                        transaction, ("$now", Clock.Now), ("$id", app.Id));
                    await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "execution_started",
                        ApplicationStatus.Dispatched, ApplicationStatus.Executing, "bot", bot.ServerId, new { taskId }, cancellationToken);
                    app = await ApplicationReader.LoadAsync(connection, app.Id, transaction, cancellationToken);
                }
                await transaction.CommitAsync(cancellationToken);
                task = await TaskReader.LoadDeliveryAsync(connection, task.Id, null, cancellationToken);
            }

            return BuildFromDelivery(task!, app, message.Type, message.Id, ParsePayload(message.PayloadJson));
        }

        if (message.Type == QueueTypes.Recovery)
        {
            var recoveryId = message.TaskId ?? GetPayloadString(message.PayloadJson, "recoveryTaskId");
            if (recoveryId is null) return null;
            var recovery = await TaskReader.LoadRecoveryAsync(connection, recoveryId, null, cancellationToken);
            if (recovery is null) return null;
            if (recovery.Status == "pending")
            {
                await DbUtil.ExecuteAsync(connection,
                    "UPDATE recovery_tasks SET status='claimed', updated_at=$now WHERE id=$id",
                    null, ("$now", Clock.Now), ("$id", recovery.Id));
                recovery = await TaskReader.LoadRecoveryAsync(connection, recoveryId, null, cancellationToken);
            }
            return BuildFromRecovery(recovery!, message.Id, ParsePayload(message.PayloadJson));
        }

        if (message.Type == QueueTypes.Retarget)
        {
            var payload = ParsePayload(message.PayloadJson);
            var changeId = GetPayloadString(message.PayloadJson, "changeId") ?? GetPayloadString(message.PayloadJson, "change_id");
            ChangeRow? change = null;
            if (changeId is not null)
                change = await ApplicationReader.LoadChangeAsync(connection, changeId, null, cancellationToken);
            if (change is not null && app is not null)
            {
                var newTarget = ApplicationReader.Location(change.NewTargetJson, "newTarget");
                var source = ApplicationReader.Location(app.SourceJson, "source");
                return new BotTaskDto(change.Id, app.Id, QueueTypes.Retarget, source.ServerId, source, newTarget,
                    app.TargetBlock, app.ItemId, app.Quantity, change.NewQuantity, change.Id, change.Status,
                    message.Id, Clock.Now, payload);
            }
        }

        if (message.Type == QueueTypes.Stop && app is not null)
        {
            var source = ApplicationReader.Location(app.SourceJson, "source");
            var target = ApplicationReader.Location(app.TargetJson, "target");
            return new BotTaskDto(message.TaskId ?? app.Id, app.Id, QueueTypes.Stop, source.ServerId, source, target,
                app.TargetBlock, app.ItemId, app.Quantity, null, null, app.Status, message.Id, Clock.Now,
                ParsePayload(message.PayloadJson));
        }

        if (app is not null)
        {
            var source = ApplicationReader.Location(app.SourceJson, "source");
            var target = ApplicationReader.Location(app.TargetJson, "target");
            return new BotTaskDto(message.TaskId ?? message.Id, app.Id, message.Type, source.ServerId, source, target,
                app.TargetBlock, app.ItemId, app.Quantity, null, null, app.Status, message.Id, Clock.Now,
                ParsePayload(message.PayloadJson));
        }

        return null;
    }

    public async Task<BotTaskDto> UpdateStatusAsync(
        string taskId,
        BotStatusRequest request,
        BotIdentity bot,
        CancellationToken cancellationToken = default)
    {
        if (request.Status is not ("in_transit" or "completed" or "failed"))
            throw new ApiException(400, "validation_error", "status 必须是 in_transit、completed 或 failed。");

        await using var connection = await _db.OpenAsync(cancellationToken);
        var task = await TaskReader.LoadDeliveryAsync(connection, taskId, null, cancellationToken)
                   ?? throw new ApiException(404, "task_not_found", "任务不存在。");
        var source = ApplicationReader.Location(task.SourceJson, "source");
        if (!string.Equals(source.ServerId, bot.ServerId, StringComparison.OrdinalIgnoreCase))
            throw new ApiException(403, "forbidden", "Bot 无权操作该任务。");

        var app = await ApplicationReader.LoadAsync(connection, task.ApplicationId, null, cancellationToken)
                  ?? throw new ApiException(404, "application_not_found", "申请不存在。");

        if (request.Status == "in_transit")
        {
            await using var transaction = connection.BeginTransaction(deferred: false);
            await DbUtil.ExecuteAsync(connection,
                "UPDATE delivery_tasks SET status='in_transit', updated_at=$now WHERE id=$id",
                transaction, ("$now", Clock.Now), ("$id", taskId));
            if (app.Status == ApplicationStatus.Dispatched)
            {
                await DbUtil.ExecuteAsync(connection,
                    "UPDATE applications SET status='executing', version=version+1, updated_at=$now WHERE id=$id",
                    transaction, ("$now", Clock.Now), ("$id", app.Id));
                await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "execution_started",
                    ApplicationStatus.Dispatched, ApplicationStatus.Executing, "bot", bot.ServerId, new { taskId }, cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }
        else if (request.Status == "completed")
        {
            if (task.Status == "completed")
                return await BuildCurrentAsync(connection, taskId, cancellationToken);

            await using var transaction = connection.BeginTransaction(deferred: false);
            await _inventory.ConsumeAsync(connection, transaction, source, task.ItemId, task.Quantity,
                task.ApplicationId, task.Id, $"app:{task.ApplicationId}:task:{task.Id}:consume", bot.ServerId,
                cancellationToken);
            await DbUtil.ExecuteAsync(connection,
                "UPDATE delivery_tasks SET status='completed', completed_at=$now, updated_at=$now WHERE id=$id",
                transaction, ("$now", Clock.Now), ("$id", taskId));
            await DbUtil.ExecuteAsync(connection,
                "UPDATE applications SET status='completed', previous_status=NULL, version=version+1, updated_at=$now WHERE id=$id",
                transaction, ("$now", Clock.Now), ("$id", task.ApplicationId));
            await ApplicationReader.WriteEventAsync(connection, transaction, task.ApplicationId, "completed",
                app.Status, ApplicationStatus.Completed, "bot", bot.ServerId,
                new { taskId, reason = request.Reason }, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        else
        {
            if (task.Status == "failed")
                return await BuildCurrentAsync(connection, taskId, cancellationToken);

            await using var transaction = connection.BeginTransaction(deferred: false);
            await _inventory.ReleaseAsync(connection, transaction, source, task.ItemId, task.Quantity,
                task.ApplicationId, task.Id, $"app:{task.ApplicationId}:task:{task.Id}:failed-release", bot.ServerId,
                "execution_failed", cancellationToken);
            await DbUtil.ExecuteAsync(connection,
                "UPDATE delivery_tasks SET status='failed', last_error=$reason, updated_at=$now WHERE id=$id",
                transaction, ("$reason", request.Reason), ("$now", Clock.Now), ("$id", taskId));
            await DbUtil.ExecuteAsync(connection,
                "UPDATE applications SET status='execution_failed', previous_status=NULL, version=version+1, updated_at=$now WHERE id=$id",
                transaction, ("$now", Clock.Now), ("$id", task.ApplicationId));
            await ApplicationReader.WriteEventAsync(connection, transaction, task.ApplicationId, "execution_failed",
                app.Status, ApplicationStatus.ExecutionFailed, "bot", bot.ServerId,
                new { taskId, reason = request.Reason }, cancellationToken);
            await ApplicationReader.WriteAlertAsync(connection, transaction, "warning", "execution_failed",
                "Bot 执行失败：" + (request.Reason ?? "未知原因"), task.ApplicationId, taskId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(task.BrokerMessageId))
        {
            try
            {
                await _queue.AckAsync(new QueueAckRequest(task.BrokerMessageId, bot.ServerId, request.Status), cancellationToken);
            }
            catch (QueueException ex)
            {
                await ApplicationReader.WriteAlertAsync(connection, null, "warning", "queue_ack_failed", ex.Message,
                    task.ApplicationId, taskId, cancellationToken);
            }
        }

        return await BuildCurrentAsync(connection, taskId, cancellationToken);
    }

    public async Task<object> GetTaskAsync(string taskId, BotIdentity bot, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        var task = await TaskReader.LoadDeliveryAsync(connection, taskId, null, cancellationToken);
        if (task is not null)
        {
            var source = ApplicationReader.Location(task.SourceJson, "source");
            if (!string.Equals(source.ServerId, bot.ServerId, StringComparison.OrdinalIgnoreCase))
                throw new ApiException(403, "forbidden", "Bot 无权访问该任务。");
            var app = await ApplicationReader.LoadAsync(connection, task.ApplicationId, null, cancellationToken);
            return new
            {
                taskId = task.Id,
                applicationId = task.ApplicationId,
                type = task.TaskType,
                status = task.Status,
                source = source,
                target = ApplicationReader.Location(task.TargetJson, "target"),
                targetBlock = task.TargetBlock,
                itemId = task.ItemId,
                quantity = task.Quantity,
                brokerMessageId = task.BrokerMessageId,
                attempts = task.Attempts,
                lastError = task.LastError,
                createdAt = task.CreatedAt,
                updatedAt = task.UpdatedAt,
                claimedAt = task.ClaimedAt,
                completedAt = task.CompletedAt,
                application = app is null ? null : await ApplicationReader.MapAsync(connection, app, true, cancellationToken: cancellationToken)
            };
        }

        var recovery = await TaskReader.LoadRecoveryAsync(connection, taskId, null, cancellationToken);
        if (recovery is not null) return RecoveryService.MapRecovery(recovery);
        throw new ApiException(404, "task_not_found", "任务不存在。");
    }

    private async Task<BotTaskDto> BuildCurrentAsync(SqliteConnection connection, string taskId, CancellationToken cancellationToken)
    {
        var task = await TaskReader.LoadDeliveryAsync(connection, taskId, null, cancellationToken)
                   ?? throw new ApiException(404, "task_not_found", "任务不存在。");
        var app = await ApplicationReader.LoadAsync(connection, task.ApplicationId, null, cancellationToken);
        return BuildFromDelivery(task, app, task.TaskType, task.BrokerMessageId, null);
    }

    private static BotTaskDto BuildFromDelivery(
        DeliveryTaskRow task,
        AppRow? app,
        string messageType,
        string? brokerMessageId,
        object? payload)
    {
        var source = ApplicationReader.Location(task.SourceJson, "source");
        var target = ApplicationReader.Location(task.TargetJson, "target");
        return new BotTaskDto(task.Id, task.ApplicationId, messageType, source.ServerId, source, target,
            task.TargetBlock, task.ItemId, task.Quantity, null, null, task.Status, brokerMessageId,
            task.CreatedAt, payload);
    }

    private static BotTaskDto BuildFromRecovery(RecoveryTaskRow task, string? brokerMessageId, object? payload) => new(
        task.Id, task.ApplicationId, QueueTypes.Recovery,
        ApplicationReader.Location(task.SourceJson, "source").ServerId,
        ApplicationReader.Location(task.SourceJson, "source"),
        ApplicationReader.Location(task.TargetJson, "target"),
        null, task.ItemId, task.MovedQty, null, null, task.Status, brokerMessageId, task.CreatedAt, payload);

    private static object? ParsePayload(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson)) return null;
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            return document.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    private static string? GetPayloadString(string? payloadJson, string property)
    {
        if (string.IsNullOrWhiteSpace(payloadJson)) return null;
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var item in document.RootElement.EnumerateObject())
                if (string.Equals(item.Name, property, StringComparison.OrdinalIgnoreCase) && item.Value.ValueKind == JsonValueKind.String)
                    return item.Value.GetString();
        }
        catch
        {
            return null;
        }
        return null;
    }

    private async Task SafeNackAsync(string messageId, string consumer, string reason, bool retryable, CancellationToken cancellationToken)
    {
        try
        {
            await _queue.NackAsync(new QueueNackRequest(messageId, consumer, reason, retryable), cancellationToken);
        }
        catch
        {
            // The message will be retried by lease expiry.
        }
    }
}
