using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Contracts;

namespace Logistics.Api.Services;

public sealed class RecoveryService
{
    private readonly Db _db;
    private readonly InventoryService _inventory;
    private readonly QueueClient _queue;

    public RecoveryService(Db db, InventoryService inventory, QueueClient queue)
    {
        _db = db;
        _inventory = inventory;
        _queue = queue;
    }

    public async Task<List<object>> ListRecoveriesAsync(string? status = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        var sql =
            """
            SELECT id, application_id, origin_task_id, status, source_json, target_json, item_id,
                   moved_qty, recovered_qty, missing_qty, broker_message_id, attempts, last_error,
                   created_at, updated_at, completed_at
            FROM recovery_tasks
            """;
        var parameters = new List<(string, object?)>();
        if (!string.IsNullOrWhiteSpace(status))
        {
            sql += " WHERE status=$status";
            parameters.Add(("$status", status));
        }
        sql += " ORDER BY created_at DESC";
        var result = new List<object>();
        await using var command = DbUtil.Command(connection, sql, null, parameters.ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(MapRecovery(TaskReader.ReadRecovery(reader)));
        return result;
    }

    public static object MapRecovery(RecoveryTaskRow row) => new
    {
        id = row.Id,
        applicationId = row.ApplicationId,
        originTaskId = row.OriginTaskId,
        status = row.Status,
        source = AppJson.Deserialize<LocationDto>(row.SourceJson),
        target = AppJson.Deserialize<LocationDto>(row.TargetJson),
        itemId = row.ItemId,
        movedQty = row.MovedQty,
        recoveredQty = row.RecoveredQty,
        missingQty = row.MissingQty,
        brokerMessageId = row.BrokerMessageId,
        attempts = row.Attempts,
        lastError = row.LastError,
        createdAt = row.CreatedAt,
        updatedAt = row.UpdatedAt,
        completedAt = row.CompletedAt
    };

    public async Task<object> RetryAsync(string recoveryId, string adminId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        var task = await TaskReader.LoadRecoveryAsync(connection, recoveryId, null, cancellationToken)
                   ?? throw new ApiException(404, "recovery_not_found", "回收任务不存在。");
        if (task.Status is "completed" or "cancelled")
            throw new ApiException(409, "invalid_state", $"回收任务状态 {task.Status} 不允许重试。");

        var actual = ApplicationReader.Location(task.SourceJson, "source");
        var request = new QueuePublishRequest(
            QueueTypes.Recovery,
            80,
            DispatchService.PartitionKey(actual),
            task.ApplicationId,
            task.Id,
            actual.ServerId,
            actual,
            ApplicationReader.Location(task.TargetJson, "target"),
            new { recoveryTaskId = task.Id, applicationId = task.ApplicationId, itemId = task.ItemId, quantity = task.MovedQty },
            $"recovery:{task.Id}:retry:{task.Attempts + 1}");
        var published = await _queue.PublishAsync(request, cancellationToken);
        await DbUtil.ExecuteAsync(connection,
            """
            UPDATE recovery_tasks SET status='pending', broker_message_id=$broker, attempts=attempts+1,
                last_error=NULL, updated_at=$now WHERE id=$id
            """,
            null, ("$broker", published.Id), ("$now", Clock.Now), ("$id", recoveryId));
        await ApplicationReader.WriteAuditAsync(connection, null, "admin", adminId, "recovery.retry",
            "recovery_task", recoveryId, null, null, cancellationToken);
        task = await TaskReader.LoadRecoveryAsync(connection, recoveryId, null, cancellationToken);
        return MapRecovery(task!);
    }

    public async Task<object> CompleteAsync(
        string recoveryId,
        RecoveryCompleteRequest request,
        string botServerId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var task = await TaskReader.LoadRecoveryAsync(connection, recoveryId, transaction, cancellationToken)
                   ?? throw new ApiException(404, "recovery_not_found", "回收任务不存在。");
        if (task.Status == "completed")
            throw new ApiException(409, "invalid_state", "回收任务已经完成。");
        if (request.RecoveredQuantity < 0 || request.RecoveredQuantity > task.MovedQty)
            throw new ApiException(400, "invalid_recovered_quantity", "recoveredQuantity 必须在 0 到 movedQty 之间。");

        var source = Normalization.Location(ApplicationReader.Location(task.SourceJson, "source"));
        var target = Normalization.Location(ApplicationReader.Location(task.TargetJson, "target"));
        if (!string.Equals(target.ServerId, botServerId, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(source.ServerId, botServerId, StringComparison.OrdinalIgnoreCase))
            throw new ApiException(403, "forbidden", "Bot 无权操作该回收任务。");

        var app = await ApplicationReader.LoadAsync(connection, task.ApplicationId, transaction, cancellationToken)
                  ?? throw new ApiException(404, "application_not_found", "申请不存在。");
        var missing = task.MovedQty - request.RecoveredQuantity;
        var change = await _inventory.ApplyRecoveryAsync(connection, transaction, target, task.ItemId,
            task.MovedQty, request.RecoveredQuantity, missing, task.ApplicationId, task.Id,
            $"recovery:{task.Id}:complete", botServerId, cancellationToken);

        if (change is null)
        {
            // The storage row may have disappeared; create a discrepancy-only accounting entry.
            await DbUtil.ExecuteAsync(connection,
                """
                INSERT INTO inventory_stock(server_id, dimension, x, y, z, container_type, item_id,
                    reported_qty, available_qty, frozen_qty, discrepancy_qty, version, updated_at)
                VALUES($server,$dimension,$x,$y,$z,$container,$item,0,$recovered,0,$missing,1,$now)
                ON CONFLICT(server_id, dimension, x, y, z, container_type, item_id) DO UPDATE SET
                    available_qty=available_qty+$recovered,
                    discrepancy_qty=discrepancy_qty+$missing,
                    version=version+1, updated_at=excluded.updated_at
                """,
                transaction,
                ("$server", target.ServerId), ("$dimension", target.Dimension), ("$x", target.X), ("$y", target.Y),
                ("$z", target.Z), ("$container", target.ContainerType), ("$item", task.ItemId),
                ("$recovered", request.RecoveredQuantity), ("$missing", missing), ("$now", Clock.Now));
        }

        if (missing > 0)
        {
            var discrepancyId = Ids.New("DSP");
            await DbUtil.ExecuteAsync(connection,
                """
                INSERT INTO inventory_discrepancies(id, application_id, task_id, item_id, server_id, dimension,
                    x, y, z, container_type, quantity, status, resolution, resolved_by, resolved_at, note, created_at)
                VALUES($id,$app,$task,$item,$server,$dimension,$x,$y,$z,$container,$qty,'open',NULL,NULL,NULL,$note,$now)
                """,
                transaction,
                ("$id", discrepancyId), ("$app", task.ApplicationId), ("$task", task.Id), ("$item", task.ItemId),
                ("$server", target.ServerId), ("$dimension", target.Dimension), ("$x", target.X), ("$y", target.Y),
                ("$z", target.Z), ("$container", target.ContainerType), ("$qty", missing),
                ("$note", request.Note), ("$now", Clock.Now));
            await ApplicationReader.WriteAlertAsync(connection, transaction, "warning", "recovery_missing",
                $"回收缺少 {missing} 个 {task.ItemId}。", task.ApplicationId, task.Id, cancellationToken);
        }

        await DbUtil.ExecuteAsync(connection,
            """
            UPDATE recovery_tasks SET status='completed', recovered_qty=$recovered, missing_qty=$missing,
                last_error=NULL, completed_at=$now, updated_at=$now WHERE id=$id
            """,
            transaction, ("$recovered", request.RecoveredQuantity), ("$missing", missing),
            ("$now", Clock.Now), ("$id", recoveryId));
        await ApplicationReader.WriteEventAsync(connection, transaction, task.ApplicationId, "recovery_completed",
            app.Status, app.Status, "bot", botServerId,
            new { recoveryTaskId = task.Id, recovered = request.RecoveredQuantity, missing, note = request.Note },
            cancellationToken);

        var remaining = Convert.ToInt32(await DbUtil.ScalarAsync(connection,
            "SELECT COUNT(1) FROM recovery_tasks WHERE application_id=$app AND status<>'completed'", transaction,
            ("$app", task.ApplicationId)));

        if (remaining == 0 && app.Status == ApplicationStatus.Recycling)
        {
            await DbUtil.ExecuteAsync(connection,
                "UPDATE applications SET status='terminated', version=version+1, updated_at=$now WHERE id=$id",
                transaction, ("$now", Clock.Now), ("$id", task.ApplicationId));
            await DbUtil.ExecuteAsync(connection,
                "UPDATE termination_requests SET stage='completed' WHERE application_id=$app AND status='approved'",
                transaction, ("$app", task.ApplicationId));
            await ApplicationReader.WriteEventAsync(connection, transaction, task.ApplicationId, "terminated",
                ApplicationStatus.Recycling, ApplicationStatus.Terminated, "system", "recovery", null, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(task.BrokerMessageId))
        {
            try
            {
                await _queue.AckAsync(new QueueAckRequest(task.BrokerMessageId, botServerId, "recovery_completed"), cancellationToken);
            }
            catch (QueueException)
            {
                // Lease expiry will make the message retryable.
            }
        }
        var updated = await TaskReader.LoadRecoveryAsync(connection, recoveryId, null, cancellationToken);
        var appRow = await ApplicationReader.LoadAsync(connection, task.ApplicationId, null, cancellationToken);
        return new
        {
            recovery = MapRecovery(updated!),
            application = appRow is null ? null : await ApplicationReader.MapAsync(connection, appRow, true, cancellationToken: cancellationToken)
        };
    }

    public async Task<List<DiscrepancyDto>> ListDiscrepanciesAsync(string? status = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        var sql =
            """
            SELECT id, application_id, task_id, item_id, quantity, status, resolution, created_at
            FROM inventory_discrepancies
            """;
        var parameters = new List<(string, object?)>();
        if (!string.IsNullOrWhiteSpace(status))
        {
            sql += " WHERE status=$status";
            parameters.Add(("$status", status));
        }
        sql += " ORDER BY created_at DESC";
        var result = new List<DiscrepancyDto>();
        await using var command = DbUtil.Command(connection, sql, null, parameters.ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new DiscrepancyDto(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetInt32(4), reader.GetString(5), reader.GetNullableString(6), reader.GetString(7)));
        }
        return result;
    }

    public async Task<DiscrepancyDto> ResolveDiscrepancyAsync(
        string discrepancyId,
        string resolution,
        string? note,
        string adminId,
        CancellationToken cancellationToken = default)
    {
        if (resolution is not ("restore" or "write_off"))
            throw new ApiException(400, "validation_error", "resolution 必须是 restore 或 write_off。");

        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(deferred: false);
        string applicationId, taskId, itemId, serverId, dimension, containerType;
        int x, y, z, quantity;
        string status;
        await using (var command = DbUtil.Command(connection,
            """
            SELECT application_id, task_id, item_id, server_id, dimension, x, y, z, container_type, quantity, status
            FROM inventory_discrepancies WHERE id=$id
            """, transaction, ("$id", discrepancyId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
                throw new ApiException(404, "discrepancy_not_found", "差异记录不存在。");
            applicationId = reader.GetString(0);
            taskId = reader.GetString(1);
            itemId = reader.GetString(2);
            serverId = reader.GetString(3);
            dimension = reader.GetString(4);
            x = reader.GetInt32(5);
            y = reader.GetInt32(6);
            z = reader.GetInt32(7);
            containerType = reader.GetString(8);
            quantity = reader.GetInt32(9);
            status = reader.GetString(10);
        }

        if (status != "open")
            throw new ApiException(409, "invalid_state", "差异记录已处理。");

        var location = new LocationDto(serverId, dimension, x, y, z, containerType);
        await _inventory.AdjustDiscrepancyAsync(connection, transaction, location, itemId, quantity,
            resolution == "restore", applicationId, taskId, $"discrepancy:{discrepancyId}:resolve", adminId, cancellationToken);
        await DbUtil.ExecuteAsync(connection,
            """
            UPDATE inventory_discrepancies SET status='resolved', resolution=$resolution, resolved_by=$admin,
                resolved_at=$now, note=$note WHERE id=$id
            """,
            transaction, ("$resolution", resolution), ("$admin", adminId), ("$now", Clock.Now),
            ("$note", note), ("$id", discrepancyId));
        await ApplicationReader.WriteEventAsync(connection, transaction, applicationId, "discrepancy_resolved",
            null, null, "admin", adminId, new { discrepancyId, resolution, note }, cancellationToken);
        await ApplicationReader.WriteAuditAsync(connection, transaction, "admin", adminId, "discrepancy.resolve",
            "inventory_discrepancy", discrepancyId, new { resolution, note }, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await using var readCommand = DbUtil.Command(connection,
            "SELECT status, resolution, created_at FROM inventory_discrepancies WHERE id=$id", null, ("$id", discrepancyId));
        await using var readReader = await readCommand.ExecuteReaderAsync(cancellationToken);
        await readReader.ReadAsync(cancellationToken);
        return new DiscrepancyDto(discrepancyId, applicationId, taskId, itemId, quantity,
            readReader.GetString(0), readReader.GetNullableString(1), readReader.GetString(2));
    }
}
