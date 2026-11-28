using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;
using Microsoft.Data.Sqlite;

namespace Logistics.Api.Services;

/// <summary>
/// Background housekeeping for server presence, Bot acknowledgement deadlines and
/// tasks that never report back. All state changes are durable SQLite writes.
/// </summary>
public sealed class MaintenanceWorker : BackgroundService
{
    private readonly Db _db;
    private readonly InventoryService _inventory;
    private readonly QueueClient _queue;
    private readonly ILogger<MaintenanceWorker> _logger;
    private readonly TimeSpan _taskTimeout = TimeSpan.FromMinutes(
        int.TryParse(Environment.GetEnvironmentVariable("TASK_TIMEOUT_MINUTES"), out var m) ? Math.Max(1, m) : 15);

    public MaintenanceWorker(Db db, InventoryService inventory, QueueClient queue, ILogger<MaintenanceWorker> logger)
    {
        _db = db;
        _inventory = inventory;
        _queue = queue;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Maintenance worker tick failed");
            }

            try { await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var nowText = Clock.Now;
        var serverCutoff = now.AddSeconds(-90).ToString("O");
        var taskCutoff = now.Subtract(_taskTimeout).ToString("O");

        List<string> expiredChanges;
        List<string> timedOutTasks;
        await using (var connection = await _db.OpenAsync(cancellationToken))
        {
            await DbUtil.ExecuteAsync(connection,
                "UPDATE game_servers SET status='offline' WHERE status='online' AND (last_seen_at IS NULL OR last_seen_at < $cutoff)",
                null, ("$cutoff", serverCutoff));

            expiredChanges = await ReadIdsAsync(connection,
                "SELECT id FROM change_requests WHERE status='awaiting_bot' AND expires_at IS NOT NULL AND expires_at < $now LIMIT 50",
                cancellationToken, ("$now", nowText));
            timedOutTasks = await ReadIdsAsync(connection,
                "SELECT id FROM delivery_tasks WHERE status IN ('queued','claimed','in_transit') AND updated_at < $cutoff LIMIT 50",
                cancellationToken, ("$cutoff", taskCutoff));
        }

        foreach (var id in expiredChanges)
            await ExpireChangeAsync(id, cancellationToken);
        foreach (var id in timedOutTasks)
            await ExpireTaskAsync(id, cancellationToken);
    }

    private async Task ExpireChangeAsync(string changeId, CancellationToken cancellationToken)
    {
        string? brokerMessageId = null;
        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var change = await ApplicationReader.LoadChangeAsync(connection, changeId, transaction, cancellationToken);
        if (change is null || change.Status != "awaiting_bot")
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }
        var app = await ApplicationReader.LoadAsync(connection, change.ApplicationId, transaction, cancellationToken);
        if (app is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }

        var source = ApplicationReader.Location(app.SourceJson, "source");
        var delta = change.NewQuantity - change.OldQuantity;
        if (delta > 0)
        {
            await _inventory.ReleaseAsync(connection, transaction, source, app.ItemId, delta, app.Id, null,
                $"change:{change.Id}:timeout-release", "system", "change_timeout_release", cancellationToken);
        }
        else if (delta < 0)
        {
            try
            {
                await _inventory.FreezeAsync(connection, transaction, source, app.ItemId, -delta, app.Id, null,
                    $"change:{change.Id}:timeout-refreeze", "system", cancellationToken);
            }
            catch (ApiException ex)
            {
                await ApplicationReader.WriteAlertAsync(connection, transaction, "error", "change_timeout_refreeze_failed",
                    "变更超时恢复数量时库存不足：" + ex.Message, app.Id, null, cancellationToken);
            }
        }

        var restoredStatus = app.Status == ApplicationStatus.ChangePending
            ? (app.PreviousStatus ?? ApplicationStatus.Executing)
            : app.Status;
        await DbUtil.ExecuteAsync(connection,
            "UPDATE change_requests SET status='timeout', decided_at=$now, reject_reason='Bot 目标确认超时' WHERE id=$id AND status='awaiting_bot'",
            transaction, ("$now", Clock.Now), ("$id", changeId));
        if (app.Status == ApplicationStatus.ChangePending)
        {
            await DbUtil.ExecuteAsync(connection,
                "UPDATE applications SET status=$status, previous_status=NULL, version=version+1, updated_at=$now WHERE id=$id",
                transaction, ("$status", restoredStatus), ("$now", Clock.Now), ("$id", app.Id));
            await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "change_timeout",
                ApplicationStatus.ChangePending, restoredStatus, "system", "maintenance",
                new { changeId, reason = "bot_ack_timeout" }, cancellationToken);
        }
        await ApplicationReader.WriteAlertAsync(connection, transaction, "warning", "change_ack_timeout",
            $"变更 {changeId} 等待 Bot 确认超时，已保留原目标。", app.Id, null, cancellationToken);
        brokerMessageId = change.BrokerMessageId;
        await transaction.CommitAsync(cancellationToken);

        await TryAckAsync(brokerMessageId, "change-timeout", cancellationToken);
    }

    private async Task ExpireTaskAsync(string taskId, CancellationToken cancellationToken)
    {
        string? brokerMessageId = null;
        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var task = await TaskReader.LoadDeliveryAsync(connection, taskId, transaction, cancellationToken);
        if (task is null || task.Status is not ("queued" or "claimed" or "in_transit"))
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }
        var app = await ApplicationReader.LoadAsync(connection, task.ApplicationId, transaction, cancellationToken);
        if (app is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }
        var source = ApplicationReader.Location(task.SourceJson, "source");
        await _inventory.ReleaseAsync(connection, transaction, source, task.ItemId, task.Quantity, app.Id, task.Id,
            $"app:{app.Id}:task:{task.Id}:timeout-release", "system", "task_timeout_release", cancellationToken);
        await DbUtil.ExecuteAsync(connection,
            "UPDATE delivery_tasks SET status='failed', last_error='任务超时未回传', updated_at=$now WHERE id=$id",
            transaction, ("$now", Clock.Now), ("$id", task.Id));
        await DbUtil.ExecuteAsync(connection,
            "UPDATE applications SET status=$status, previous_status=NULL, version=version+1, updated_at=$now WHERE id=$id",
            transaction, ("$status", ApplicationStatus.ExecutionFailed), ("$now", Clock.Now), ("$id", app.Id));
        await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "execution_failed",
            app.Status, ApplicationStatus.ExecutionFailed, "system", "maintenance",
            new { taskId, reason = "task_timeout" }, cancellationToken);
        await ApplicationReader.WriteAlertAsync(connection, transaction, "warning", "task_timeout",
            $"任务 {taskId} 超时未回传，已回滚冻结库存。", app.Id, task.Id, cancellationToken);
        brokerMessageId = task.BrokerMessageId;
        await transaction.CommitAsync(cancellationToken);

        await TryAckAsync(brokerMessageId, "task-timeout", cancellationToken);
    }

    private async Task TryAckAsync(string? messageId, string result, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(messageId)) return;
        try { await _queue.AckAsync(new QueueAckRequest(messageId, "maintenance", result), cancellationToken); }
        catch (QueueException ex) { _logger.LogWarning(ex, "Failed to ack timeout message {MessageId}", messageId); }
    }

    private static async Task<List<string>> ReadIdsAsync(SqliteConnection connection, string sql,
        CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        var result = new List<string>();
        await using var command = DbUtil.Command(connection, sql, null, parameters);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(reader.GetString(0));
        return result;
    }
}
