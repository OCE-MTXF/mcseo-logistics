using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Contracts;
using Microsoft.Data.Sqlite;

namespace Logistics.Api.Services;

public sealed record DispatchOutcome(bool Dispatched, string? ErrorCode = null, string? ErrorMessage = null);

public sealed record DeliveryTaskRow(
    string Id,
    string ApplicationId,
    string TaskType,
    string Status,
    string SourceJson,
    string TargetJson,
    string? TargetBlock,
    string ItemId,
    int Quantity,
    string? BrokerMessageId,
    int Attempts,
    string? LastError,
    string CreatedAt,
    string UpdatedAt,
    string? ClaimedAt,
    string? CompletedAt);

public sealed record RecoveryTaskRow(
    string Id,
    string ApplicationId,
    string OriginTaskId,
    string Status,
    string SourceJson,
    string TargetJson,
    string ItemId,
    int MovedQty,
    int RecoveredQty,
    int MissingQty,
    string? BrokerMessageId,
    int Attempts,
    string? LastError,
    string CreatedAt,
    string UpdatedAt,
    string? CompletedAt);

public static class TaskReader
{
    public static async Task<DeliveryTaskRow?> LoadDeliveryAsync(
        SqliteConnection connection,
        string id,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        await using var command = DbUtil.Command(connection,
            """
            SELECT id, application_id, task_type, status, source_json, target_json, target_block,
                   item_id, quantity, broker_message_id, attempts, last_error, created_at, updated_at,
                   claimed_at, completed_at
            FROM delivery_tasks WHERE id=$id
            """,
            transaction, ("$id", id));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadDelivery(reader);
    }

    public static DeliveryTaskRow ReadDelivery(SqliteDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
        reader.GetString(5), reader.GetNullableString(6), reader.GetString(7), reader.GetInt32(8),
        reader.GetNullableString(9), reader.GetInt32(10), reader.GetNullableString(11), reader.GetString(12),
        reader.GetString(13), reader.GetNullableString(14), reader.GetNullableString(15));

    public static async Task<DeliveryTaskRow?> LoadLatestDeliveryAsync(
        SqliteConnection connection,
        string applicationId,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        await using var command = DbUtil.Command(connection,
            """
            SELECT id, application_id, task_type, status, source_json, target_json, target_block,
                   item_id, quantity, broker_message_id, attempts, last_error, created_at, updated_at,
                   claimed_at, completed_at
            FROM delivery_tasks WHERE application_id=$app ORDER BY created_at DESC LIMIT 1
            """,
            transaction, ("$app", applicationId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadDelivery(reader);
    }

    public static async Task<RecoveryTaskRow?> LoadRecoveryAsync(
        SqliteConnection connection,
        string id,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        await using var command = DbUtil.Command(connection,
            """
            SELECT id, application_id, origin_task_id, status, source_json, target_json, item_id,
                   moved_qty, recovered_qty, missing_qty, broker_message_id, attempts, last_error,
                   created_at, updated_at, completed_at
            FROM recovery_tasks WHERE id=$id
            """,
            transaction, ("$id", id));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadRecovery(reader);
    }

    public static RecoveryTaskRow ReadRecovery(SqliteDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
        reader.GetString(5), reader.GetString(6), reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9),
        reader.GetNullableString(10), reader.GetInt32(11), reader.GetNullableString(12), reader.GetString(13),
        reader.GetString(14), reader.GetNullableString(15));
}

public sealed class DispatchService
{
    private const string AdminActor = "admin";
    private readonly Db _db;
    private readonly InventoryService _inventory;
    private readonly QueueClient _queue;

    public DispatchService(Db db, InventoryService inventory, QueueClient queue)
    {
        _db = db;
        _inventory = inventory;
        _queue = queue;
    }

    public async Task<ApplicationDto> ApproveApplicationAsync(
        string applicationId,
        string adminId,
        string? reason,
        string? ip = null,
        CancellationToken cancellationToken = default)
    {
        await using (var connection = await _db.OpenAsync(cancellationToken))
        await using (var transaction = connection.BeginTransaction())
        {
            var row = await ApplicationReader.LoadAsync(connection, applicationId, transaction, cancellationToken);
            if (row is null) throw new ApiException(404, "application_not_found", "申请不存在。");
            if (row.Status != ApplicationStatus.PendingApproval)
                throw new ApiException(409, "invalid_state", $"当前状态 {row.Status} 不允许审批。");

            var now = Clock.Now;
            await DbUtil.ExecuteAsync(connection,
                """
                UPDATE applications SET status='approved', approved_at=$now, approved_by=$admin,
                    version=version+1, updated_at=$now, reject_reason=NULL WHERE id=$id
                """,
                transaction, ("$now", now), ("$admin", adminId), ("$id", applicationId));
            await DbUtil.ExecuteAsync(connection,
                """
                INSERT INTO approval_records(id, subject_type, subject_id, decision, reason, admin_id, created_at)
                VALUES($id,'application',$app,'approved',$reason,$admin,$now)
                """,
                transaction,
                ("$id", Ids.New("APR")), ("$app", applicationId),
                ("$reason", string.IsNullOrWhiteSpace(reason) ? null : reason), ("$admin", adminId), ("$now", now));
            await ApplicationReader.WriteEventAsync(connection, transaction, applicationId, "approved",
                ApplicationStatus.PendingApproval, ApplicationStatus.Approved, AdminActor, adminId,
                new { reason }, cancellationToken);
            await ApplicationReader.WriteAuditAsync(connection, transaction, AdminActor, adminId, "application.approve",
                "application", applicationId, new { reason }, ip, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await TryDispatchAsync(applicationId, adminId, explicitRequest: false, ip, cancellationToken);
        return await GetApplicationAsync(applicationId, cancellationToken);
    }

    public async Task<ApplicationDto> RejectApplicationAsync(
        string applicationId,
        string adminId,
        string reason,
        string? ip = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ApiException(400, "validation_error", "拒绝原因 reason 必填。");

        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();
        var row = await ApplicationReader.LoadAsync(connection, applicationId, transaction, cancellationToken);
        if (row is null) throw new ApiException(404, "application_not_found", "申请不存在。");
        if (row.Status != ApplicationStatus.PendingApproval)
            throw new ApiException(409, "invalid_state", $"当前状态 {row.Status} 不允许拒绝。");

        var now = Clock.Now;
        await DbUtil.ExecuteAsync(connection,
            "UPDATE applications SET status='rejected', reject_reason=$reason, version=version+1, updated_at=$now WHERE id=$id",
            transaction, ("$reason", reason.Trim()), ("$now", now), ("$id", applicationId));
        await DbUtil.ExecuteAsync(connection,
            """
            INSERT INTO approval_records(id, subject_type, subject_id, decision, reason, admin_id, created_at)
            VALUES($id,'application',$app,'rejected',$reason,$admin,$now)
            """,
            transaction, ("$id", Ids.New("APR")), ("$app", applicationId), ("$reason", reason.Trim()),
            ("$admin", adminId), ("$now", now));
        await ApplicationReader.WriteEventAsync(connection, transaction, applicationId, "rejected",
            ApplicationStatus.PendingApproval, ApplicationStatus.Rejected, AdminActor, adminId, new { reason }, cancellationToken);
        await ApplicationReader.WriteAuditAsync(connection, transaction, AdminActor, adminId, "application.reject",
            "application", applicationId, new { reason }, ip, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetApplicationAsync(applicationId, cancellationToken);
    }

    public async Task<DispatchOutcome> TryDispatchAsync(
        string applicationId,
        string actorId,
        bool explicitRequest,
        string? ip = null,
        CancellationToken cancellationToken = default)
    {
        DeliveryTaskRow? task = null;
        AppRow? app = null;
        LocationDto source;
        string payloadJson;

        await using (var connection = await _db.OpenAsync(cancellationToken))
        await using (var transaction = connection.BeginTransaction(deferred: false))
        {
            app = await ApplicationReader.LoadAsync(connection, applicationId, transaction, cancellationToken);
            if (app is null) throw new ApiException(404, "application_not_found", "申请不存在。");
            if (app.Status == ApplicationStatus.Dispatched && !explicitRequest)
                return new DispatchOutcome(true);
            if (app.Status != ApplicationStatus.Approved)
                throw new ApiException(409, "invalid_state", $"当前状态 {app.Status} 不允许下发。");

            source = ApplicationReader.Location(app.SourceJson, "source");
            var target = ApplicationReader.Location(app.TargetJson, "target");
            var stock = await _inventory.GetAsync(connection, transaction, source, app.ItemId, cancellationToken);
            if (stock is null || stock.Available < app.Quantity)
            {
                await transaction.RollbackAsync(cancellationToken);
                if (explicitRequest)
                    throw new ApiException(409, "insufficient_stock",
                        $"库存不足：可用 {stock?.Available ?? 0}，需要 {app.Quantity}。");
                return new DispatchOutcome(false, "insufficient_stock", "库存不足。");
            }

            var taskId = Ids.New("TASK");
            var now = Clock.Now;
            var targetBlock = app.TargetBlock;
            payloadJson = AppJson.Serialize(new
            {
                applicationId,
                taskId,
                itemId = app.ItemId,
                quantity = app.Quantity,
                targetBlock,
                requirement = app.Requirement
            });

            await DbUtil.ExecuteAsync(connection,
                """
                INSERT INTO delivery_tasks(id, application_id, task_type, status, source_json, target_json, target_block,
                    item_id, quantity, broker_message_id, attempts, last_error, created_at, updated_at, claimed_at, completed_at)
                VALUES($id,$app,'transport','queued',$source,$target,$targetBlock,$item,$qty,NULL,0,NULL,$now,$now,NULL,NULL)
                """,
                transaction,
                ("$id", taskId), ("$app", applicationId), ("$source", app.SourceJson), ("$target", app.TargetJson),
                ("$targetBlock", targetBlock), ("$item", app.ItemId), ("$qty", app.Quantity), ("$now", now));

            await _inventory.FreezeAsync(connection, transaction, source, app.ItemId, app.Quantity,
                applicationId, taskId, $"app:{applicationId}:task:{taskId}:freeze", actorId, cancellationToken);

            await DbUtil.ExecuteAsync(connection,
                """
                UPDATE applications SET status='dispatched', previous_status=NULL, version=version+1, updated_at=$now
                WHERE id=$id
                """,
                transaction, ("$now", now), ("$id", applicationId));
            await ApplicationReader.WriteEventAsync(connection, transaction, applicationId, "dispatched",
                ApplicationStatus.Approved, ApplicationStatus.Dispatched, AdminActor, actorId, new { taskId }, cancellationToken);
            await ApplicationReader.WriteAuditAsync(connection, transaction, AdminActor, actorId, "application.dispatch",
                "application", applicationId, new { taskId }, ip, cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            task = new DeliveryTaskRow(taskId, applicationId, "transport", "queued", app.SourceJson, app.TargetJson,
                targetBlock, app.ItemId, app.Quantity, null, 0, null, now, now, null, null);

            var publishRequest = new QueuePublishRequest(
                QueueTypes.Transport,
                10,
                PartitionKey(source),
                applicationId,
                taskId,
                source.ServerId,
                source,
                target,
                AppJson.Deserialize<object>(payloadJson),
                $"transport:{taskId}");

            try
            {
                var published = await _queue.PublishAsync(publishRequest, cancellationToken);
                await DbUtil.ExecuteAsync(connection,
                    "UPDATE delivery_tasks SET broker_message_id=$broker, attempts=1, updated_at=$now WHERE id=$id",
                    null, ("$broker", published.Id), ("$now", Clock.Now), ("$id", taskId));
                return new DispatchOutcome(true);
            }
            catch (Exception ex) when (ex is QueueException or HttpRequestException)
            {
                await CompensateDispatchAsync(connection, applicationId, taskId, app, source, ex.Message, cancellationToken);
                if (explicitRequest)
                    throw new ApiException(500, "queue_publish_failed", "队列发布失败，已回滚库存。");
                return new DispatchOutcome(false, "queue_publish_failed", ex.Message);
            }
        }
    }

    private async Task CompensateDispatchAsync(
        SqliteConnection connection,
        string applicationId,
        string taskId,
        AppRow app,
        LocationDto source,
        string error,
        CancellationToken cancellationToken)
    {
        await using var transaction = connection.BeginTransaction(deferred: false);
        await _inventory.ReleaseAsync(connection, transaction, source, app.ItemId, app.Quantity,
            applicationId, taskId, $"app:{applicationId}:task:{taskId}:freeze-compensation", "system",
            "freeze_compensated", cancellationToken);
        await DbUtil.ExecuteAsync(connection,
            "UPDATE delivery_tasks SET status='failed', last_error=$error, updated_at=$now WHERE id=$id",
            transaction, ("$error", error), ("$now", Clock.Now), ("$id", taskId));
        await DbUtil.ExecuteAsync(connection,
            """
            UPDATE applications SET status='approved', version=version+1, updated_at=$now
            WHERE id=$id AND status='dispatched'
            """,
            transaction, ("$now", Clock.Now), ("$id", applicationId));
        await ApplicationReader.WriteEventAsync(connection, transaction, applicationId, "dispatch_failed",
            ApplicationStatus.Dispatched, ApplicationStatus.Approved, "system", "queue-broker",
            new { taskId, error }, cancellationToken);
        await ApplicationReader.WriteAlertAsync(connection, transaction, "error", "queue_publish_failed",
            "下发消息发布失败，库存已回滚：" + error, applicationId, taskId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<ApplicationDto> ForceTerminateAsync(
        string applicationId,
        string adminId,
        string reason,
        string? ip = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ApiException(400, "validation_error", "终止原因 reason 必填。");

        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var app = await ApplicationReader.LoadAsync(connection, applicationId, transaction, cancellationToken);
        if (app is null) throw new ApiException(404, "application_not_found", "应用不存在。");
        if (app.Status is ApplicationStatus.Completed or ApplicationStatus.Rejected or ApplicationStatus.Cancelled
            or ApplicationStatus.Terminated or ApplicationStatus.ExecutionFailed)
            throw new ApiException(409, "invalid_state", $"当前状态 {app.Status} 不允许强制终止。");

        var source = ApplicationReader.Location(app.SourceJson, "source");

        // Release frozen stock tied to open delivery tasks.
        var tasks = new List<DeliveryTaskRow>();
        await using (var command = DbUtil.Command(connection,
            """
            SELECT id, application_id, task_type, status, source_json, target_json, target_block,
                   item_id, quantity, broker_message_id, attempts, last_error, created_at, updated_at,
                   claimed_at, completed_at
            FROM delivery_tasks WHERE application_id=$app AND status IN ('queued','claimed','in_transit')
            """, transaction, ("$app", applicationId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken)) tasks.Add(TaskReader.ReadDelivery(reader));
        }

        foreach (var task in tasks)
        {
            var taskSource = ApplicationReader.Location(task.SourceJson, "source");
            await _inventory.ReleaseAsync(connection, transaction, taskSource, task.ItemId, task.Quantity,
                applicationId, task.Id, $"app:{applicationId}:task:{task.Id}:force-release", adminId,
                "force_release", cancellationToken);
            await DbUtil.ExecuteAsync(connection,
                "UPDATE delivery_tasks SET status='cancelled', last_error=$reason, updated_at=$now WHERE id=$id",
                transaction, ("$reason", reason), ("$now", Clock.Now), ("$id", task.Id));
        }

        // Release any extra stock frozen for a pending positive change.
        var activeChange = await ApplicationReader.LoadActiveChangeAsync(connection, applicationId, transaction, cancellationToken);
        if (activeChange is not null)
        {
            var delta = activeChange.NewQuantity - activeChange.OldQuantity;
            if (delta > 0)
            {
                await _inventory.ReleaseAsync(connection, transaction, source, app.ItemId, delta,
                    applicationId, null, $"change:{activeChange.Id}:force-release", adminId,
                    "force_release", cancellationToken);
            }
            await DbUtil.ExecuteAsync(connection,
                "UPDATE change_requests SET status='rejected', reject_reason=$reason, decided_by=$admin, decided_at=$now WHERE id=$id",
                transaction, ("$reason", reason), ("$admin", adminId), ("$now", Clock.Now), ("$id", activeChange.Id));
        }

        await DbUtil.ExecuteAsync(connection,
            """
            UPDATE applications SET status='terminated', previous_status=NULL, version=version+1, updated_at=$now
            WHERE id=$id
            """,
            transaction, ("$now", Clock.Now), ("$id", applicationId));
        await DbUtil.ExecuteAsync(connection,
            """
            UPDATE termination_requests SET status='approved', decided_by=$admin, decided_at=$now, stage='force_terminated'
            WHERE application_id=$app AND status='pending'
            """,
            transaction, ("$admin", adminId), ("$now", Clock.Now), ("$app", applicationId));
        await ApplicationReader.WriteEventAsync(connection, transaction, applicationId, "force_terminated",
            app.Status, ApplicationStatus.Terminated, AdminActor, adminId, new { reason }, cancellationToken);
        await ApplicationReader.WriteAuditAsync(connection, transaction, AdminActor, adminId, "application.force-terminate",
            "application", applicationId, new { reason }, ip, cancellationToken);
        await ApplicationReader.WriteAlertAsync(connection, transaction, "warning", "force_terminated",
            "管理员强制终止申请：" + reason, applicationId, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        if (app.Status is ApplicationStatus.Dispatched or ApplicationStatus.Executing)
        {
            await TryPublishStopAsync(connection, applicationId, reason, $"force:{applicationId}:stop", cancellationToken);
        }

        return await GetApplicationAsync(applicationId, cancellationToken);
    }

    public async Task<List<ChangeRequestDto>> ListChangesAsync(string? status = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        var sql =
            """
            SELECT id, application_id, old_target_json, new_target_json, old_quantity, new_quantity,
                   status, reject_reason, requested_by, requested_at, decided_by, decided_at, bot_confirmed_at, broker_message_id
            FROM change_requests
            """;
        var parameters = new List<(string, object?)>();
        if (!string.IsNullOrWhiteSpace(status))
        {
            sql += " WHERE status=$status";
            parameters.Add(("$status", status));
        }
        sql += " ORDER BY requested_at DESC";
        var result = new List<ChangeRequestDto>();
        await using var command = DbUtil.Command(connection, sql, null, parameters.ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(ApplicationReader.MapChange(ApplicationReader.ReadChange(reader)));
        return result;
    }

    public async Task<ApplicationDto> ApproveChangeAsync(
        string changeId,
        string adminId,
        string? ip = null,
        CancellationToken cancellationToken = default)
    {
        ChangeRow change;
        AppRow app;
        LocationDto source;
        int delta;
        string? deliveryTaskId = null;
        var extraFrozen = false;
        var released = false;

        await using (var connection = await _db.OpenAsync(cancellationToken))
        await using (var transaction = connection.BeginTransaction(deferred: false))
        {
            change = await ApplicationReader.LoadChangeAsync(connection, changeId, transaction, cancellationToken)
                     ?? throw new ApiException(404, "change_not_found", "变更申请不存在。");
            if (change.Status != "pending")
                throw new ApiException(409, "invalid_state", $"变更状态 {change.Status} 不允许审批。");
            app = await ApplicationReader.LoadAsync(connection, change.ApplicationId, transaction, cancellationToken)
                  ?? throw new ApiException(404, "application_not_found", "申请不存在。");
            if (app.Status != ApplicationStatus.ChangePending)
                throw new ApiException(409, "invalid_state", $"申请状态 {app.Status} 不是 change_pending。");

            var activeTask = await TaskReader.LoadLatestDeliveryAsync(connection, app.Id, transaction, cancellationToken);
            deliveryTaskId = activeTask?.Id;
            source = ApplicationReader.Location(app.SourceJson, "source");
            delta = change.NewQuantity - change.OldQuantity;
            try
            {
                if (delta > 0)
                {
                    await _inventory.FreezeAsync(connection, transaction, source, app.ItemId, delta,
                        app.Id, null, $"change:{change.Id}:freeze", adminId, cancellationToken);
                    extraFrozen = true;
                }
                else if (delta < 0)
                {
                    await _inventory.ReleaseAsync(connection, transaction, source, app.ItemId, -delta,
                        app.Id, null, $"change:{change.Id}:release", adminId, "change_release", cancellationToken);
                    released = true;
                }
            }
            catch (ApiException ex) when (ex.Code == "insufficient_stock")
            {
                await transaction.RollbackAsync(cancellationToken);
                await RejectChangeForStockAsync(change, adminId, ex.Message, cancellationToken);
                throw new ApiException(409, "insufficient_stock", "库存不足，变更已拒绝并恢复申请原状态。");
            }

            var now = Clock.Now;
            var ackSeconds = int.TryParse(Environment.GetEnvironmentVariable("CHANGE_ACK_TIMEOUT_SECONDS"), out var configuredAck)
                ? Math.Clamp(configuredAck, 5, 600)
                : 30;
            var expiresAt = DateTimeOffset.UtcNow.AddSeconds(ackSeconds).ToString("O");
            await DbUtil.ExecuteAsync(connection,
                """
                UPDATE change_requests SET status='awaiting_bot', decided_by=$admin, decided_at=$now, expires_at=$expires
                WHERE id=$id
                """,
                transaction, ("$admin", adminId), ("$now", now), ("$expires", expiresAt), ("$id", changeId));
            await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "change_approved", app.Status,
                app.Status, AdminActor, adminId, new { changeId, newQuantity = change.NewQuantity }, cancellationToken);
            await ApplicationReader.WriteAuditAsync(connection, transaction, AdminActor, adminId, "change.approve",
                "change_request", changeId, new { change.NewQuantity }, ip, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var newTarget = ApplicationReader.Location(change.NewTargetJson, "newTarget");
        var sourceLocation = ApplicationReader.Location(app.SourceJson, "source");
        var request = new QueuePublishRequest(
            QueueTypes.Retarget,
            90,
            PartitionKey(newTarget),
            app.Id,
            deliveryTaskId,
            newTarget.ServerId,
            sourceLocation,
            newTarget,
            new
            {
                changeId,
                newTarget,
                newQuantity = change.NewQuantity,
                oldTarget = ApplicationReader.Location(change.OldTargetJson, "oldTarget"),
                oldQuantity = change.OldQuantity,
                itemId = app.ItemId,
                applicationId = app.Id
            },
            $"change:{changeId}:retarget");

        try
        {
            var published = await _queue.PublishAsync(request, cancellationToken);
            await using var connection = await _db.OpenAsync(cancellationToken);
            await DbUtil.ExecuteAsync(connection,
                "UPDATE change_requests SET broker_message_id=$broker WHERE id=$id",
                null, ("$broker", published.Id), ("$id", changeId));
        }
        catch (Exception ex) when (ex is QueueException or HttpRequestException)
        {
            await using var connection = await _db.OpenAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction(deferred: false);
            var currentApp = await ApplicationReader.LoadAsync(connection, app.Id, transaction, cancellationToken);
            var currentSource = currentApp is null
                ? ApplicationReader.Location(app.SourceJson, "source")
                : ApplicationReader.Location(currentApp.SourceJson, "source");
            if (extraFrozen)
            {
                await _inventory.ReleaseAsync(connection, transaction, currentSource, app.ItemId, delta,
                    app.Id, null, $"change:{changeId}:freeze-compensation", "system", "freeze_compensated", cancellationToken);
            }
            else if (released)
            {
                try
                {
                    await _inventory.FreezeAsync(connection, transaction, currentSource, app.ItemId, -delta,
                        app.Id, null, $"change:{changeId}:release-compensation", "system", cancellationToken);
                }
                catch (ApiException)
                {
                    await ApplicationReader.WriteAlertAsync(connection, transaction, "error", "change_compensation_failed",
                        "变更发布失败且无法恢复冻结库存。", app.Id, null, cancellationToken);
                }
            }
            await DbUtil.ExecuteAsync(connection,
                "UPDATE change_requests SET status='pending', decided_by=NULL, decided_at=NULL, broker_message_id=NULL WHERE id=$id",
                transaction, ("$id", changeId));
            await ApplicationReader.WriteAlertAsync(connection, transaction, "error", "queue_publish_failed",
                "变更消息发布失败，已回滚库存：" + ex.Message, app.Id, null, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            throw new ApiException(500, "queue_publish_failed", "变更消息发布失败，已回滚。");
        }

        return await GetApplicationAsync(app.Id, cancellationToken);
    }

    private async Task RejectChangeForStockAsync(ChangeRow change, string adminId, string reason, CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var app = await ApplicationReader.LoadAsync(connection, change.ApplicationId, transaction, cancellationToken);
        var now = Clock.Now;
        await DbUtil.ExecuteAsync(connection,
            "UPDATE change_requests SET status='rejected', reject_reason=$reason, decided_by=$admin, decided_at=$now WHERE id=$id",
            transaction, ("$reason", reason), ("$admin", adminId), ("$now", now), ("$id", change.Id));
        if (app is not null && app.Status == ApplicationStatus.ChangePending)
        {
            await DbUtil.ExecuteAsync(connection,
                """
                UPDATE applications SET status=COALESCE(previous_status,'approved'), previous_status=NULL,
                    version=version+1, updated_at=$now WHERE id=$id
                """,
                transaction, ("$now", now), ("$id", app.Id));
            await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "change_rejected",
                ApplicationStatus.ChangePending, app.PreviousStatus ?? ApplicationStatus.Approved, AdminActor, adminId,
                new { changeId = change.Id, reason }, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<ApplicationDto> RejectChangeAsync(
        string changeId,
        string adminId,
        string? reason,
        string? ip = null,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var change = await ApplicationReader.LoadChangeAsync(connection, changeId, transaction, cancellationToken)
                     ?? throw new ApiException(404, "change_not_found", "变更申请不存在。");
        if (change.Status != "pending")
            throw new ApiException(409, "invalid_state", $"变更状态 {change.Status} 不允许拒绝。");

        var app = await ApplicationReader.LoadAsync(connection, change.ApplicationId, transaction, cancellationToken)
                  ?? throw new ApiException(404, "application_not_found", "申请不存在。");
        var now = Clock.Now;
        await DbUtil.ExecuteAsync(connection,
            """
            UPDATE change_requests SET status='rejected', reject_reason=$reason, decided_by=$admin, decided_at=$now
            WHERE id=$id
            """,
            transaction, ("$reason", string.IsNullOrWhiteSpace(reason) ? "管理员拒绝" : reason.Trim()),
            ("$admin", adminId), ("$now", now), ("$id", changeId));
        if (app.Status == ApplicationStatus.ChangePending)
        {
            await DbUtil.ExecuteAsync(connection,
                """
                UPDATE applications SET status=COALESCE(previous_status,'approved'), previous_status=NULL,
                    version=version+1, updated_at=$now WHERE id=$id
                """,
                transaction, ("$now", now), ("$id", app.Id));
            await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "change_rejected",
                ApplicationStatus.ChangePending, app.PreviousStatus ?? ApplicationStatus.Approved, AdminActor, adminId,
                new { changeId, reason }, cancellationToken);
        }
        await ApplicationReader.WriteAuditAsync(connection, transaction, AdminActor, adminId, "change.reject",
            "change_request", changeId, new { reason }, ip, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetApplicationAsync(app.Id, cancellationToken);
    }

    public async Task<ApplicationDto> HandleTargetAckAsync(
        string changeId,
        bool accepted,
        string? reason,
        string botServerId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var change = await ApplicationReader.LoadChangeAsync(connection, changeId, transaction, cancellationToken)
                     ?? throw new ApiException(404, "change_not_found", "变更申请不存在。");
        if (change.Status != "awaiting_bot")
            throw new ApiException(409, "invalid_state", $"变更状态 {change.Status} 不允许确认。");
        var app = await ApplicationReader.LoadAsync(connection, change.ApplicationId, transaction, cancellationToken)
                  ?? throw new ApiException(404, "application_not_found", "申请不存在。");
        if (app.Status != ApplicationStatus.ChangePending)
            throw new ApiException(409, "invalid_state", $"申请状态 {app.Status} 不是 change_pending。");

        var source = ApplicationReader.Location(app.SourceJson, "source");
        if (!string.Equals(source.ServerId, botServerId, StringComparison.OrdinalIgnoreCase))
            throw new ApiException(403, "forbidden", "Bot 无权操作该申请。");

        var delta = change.NewQuantity - change.OldQuantity;
        var now = Clock.Now;
        if (accepted)
        {
            await DbUtil.ExecuteAsync(connection,
                """
                UPDATE applications SET target_json=$target, quantity=$quantity,
                    status=COALESCE(previous_status,'approved'), previous_status=NULL,
                    version=version+1, updated_at=$now WHERE id=$id
                """,
                transaction,
                ("$target", change.NewTargetJson), ("$quantity", change.NewQuantity), ("$now", now), ("$id", app.Id));
            await DbUtil.ExecuteAsync(connection,
                "UPDATE change_requests SET status='approved', bot_confirmed_at=$now, decided_at=COALESCE(decided_at,$now) WHERE id=$id",
                transaction, ("$now", now), ("$id", changeId));
            // Keep the active delivery task in sync with the confirmed change.
            await DbUtil.ExecuteAsync(connection,
                """
                UPDATE delivery_tasks SET target_json=$target, quantity=$quantity, updated_at=$now
                WHERE application_id=$app AND status IN ('queued','claimed','in_transit')
                """,
                transaction,
                ("$target", change.NewTargetJson), ("$quantity", change.NewQuantity), ("$now", now), ("$app", app.Id));
            await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "change_confirmed",
                ApplicationStatus.ChangePending, app.PreviousStatus ?? ApplicationStatus.Approved, "bot", botServerId,
                new { changeId, target = AppJson.Deserialize<LocationDto>(change.NewTargetJson), quantity = change.NewQuantity },
                cancellationToken);
        }
        else
        {
            await DbUtil.ExecuteAsync(connection,
                """
                UPDATE change_requests SET status='rejected', reject_reason=$reason,
                    bot_confirmed_at=$now, decided_at=COALESCE(decided_at,$now) WHERE id=$id
                """,
                transaction, ("$reason", string.IsNullOrWhiteSpace(reason) ? "Bot 拒绝变更" : reason.Trim()),
                ("$now", now), ("$id", changeId));
            await DbUtil.ExecuteAsync(connection,
                """
                UPDATE applications SET status=COALESCE(previous_status,'approved'), previous_status=NULL,
                    version=version+1, updated_at=$now WHERE id=$id
                """,
                transaction, ("$now", now), ("$id", app.Id));
            if (delta > 0)
            {
                await _inventory.ReleaseAsync(connection, transaction, source, app.ItemId, delta,
                    app.Id, null, $"change:{changeId}:freeze-reversal", "system", "change_reversal", cancellationToken);
            }
            else if (delta < 0)
            {
                try
                {
                    await _inventory.FreezeAsync(connection, transaction, source, app.ItemId, -delta,
                        app.Id, null, $"change:{changeId}:release-reversal", "system", cancellationToken);
                }
                catch (ApiException)
                {
                    await ApplicationReader.WriteAlertAsync(connection, transaction, "error", "change_reversal_failed",
                        "变更被 Bot 拒绝，但无法恢复原库存冻结。", app.Id, null, cancellationToken);
                }
            }
            await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "change_rejected_by_bot",
                ApplicationStatus.ChangePending, app.PreviousStatus ?? ApplicationStatus.Approved, "bot", botServerId,
                new { changeId, reason }, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(change.BrokerMessageId))
        {
            try
            {
                await _queue.AckAsync(new QueueAckRequest(change.BrokerMessageId, botServerId, accepted ? "target_accepted" : "target_rejected"),
                    cancellationToken);
            }
            catch (QueueException)
            {
                // The lease will expire if the queue is temporarily unavailable.
            }
        }
        return await GetApplicationAsync(app.Id, cancellationToken);
    }

    public async Task<List<TerminationRequestDto>> ListTerminationsAsync(string? status = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        var sql =
            """
            SELECT id, application_id, reason, requested_by_type, requested_by, status,
                   decided_by, decided_at, stage, created_at, broker_message_id
            FROM termination_requests
            """;
        var parameters = new List<(string, object?)>();
        if (!string.IsNullOrWhiteSpace(status))
        {
            sql += " WHERE status=$status";
            parameters.Add(("$status", status));
        }
        sql += " ORDER BY created_at DESC";
        var result = new List<TerminationRequestDto>();
        await using var command = DbUtil.Command(connection, sql, null, parameters.ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(ApplicationReader.MapTermination(ApplicationReader.ReadTermination(reader)));
        return result;
    }

    public async Task<ApplicationDto> ApproveTerminationAsync(
        string terminationId,
        string adminId,
        string? reason,
        string? ip = null,
        CancellationToken cancellationToken = default)
    {
        string applicationId;
        bool publishStop = false;
        string? taskId = null;
        string stopReason = "";

        await using (var connection = await _db.OpenAsync(cancellationToken))
        await using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var termination = await ApplicationReader.LoadTerminationAsync(connection, terminationId, transaction, cancellationToken)
                              ?? throw new ApiException(404, "termination_not_found", "终止申请不存在。");
            if (termination.Status != "pending")
                throw new ApiException(409, "invalid_state", $"终止申请状态 {termination.Status} 不允许审批。");
            var app = await ApplicationReader.LoadAsync(connection, termination.ApplicationId, transaction, cancellationToken)
                      ?? throw new ApiException(404, "application_not_found", "申请不存在。");
            applicationId = app.Id;
            stopReason = termination.Reason;
            var now = Clock.Now;

            var effectiveStatus = app.Status;
            if (app.Status == ApplicationStatus.ChangePending)
            {
                var activeChange = await ApplicationReader.LoadActiveChangeAsync(connection, app.Id, transaction, cancellationToken);
                if (activeChange is not null)
                {
                    if (activeChange.Status == "awaiting_bot" && activeChange.NewQuantity > activeChange.OldQuantity)
                    {
                        var changeSource = ApplicationReader.Location(app.SourceJson, "source");
                        await _inventory.ReleaseAsync(connection, transaction, changeSource, app.ItemId,
                            activeChange.NewQuantity - activeChange.OldQuantity, app.Id, null,
                            $"change:{activeChange.Id}:termination-release", adminId, "termination_release", cancellationToken);
                    }
                    await DbUtil.ExecuteAsync(connection,
                        "UPDATE change_requests SET status='rejected', reject_reason='申请终止', decided_by=$admin, decided_at=$now WHERE id=$id",
                        transaction, ("$admin", adminId), ("$now", now), ("$id", activeChange.Id));
                }
                effectiveStatus = app.PreviousStatus ?? ApplicationStatus.Approved;
            }

            if (effectiveStatus is ApplicationStatus.PendingApproval or ApplicationStatus.Approved)
            {
                // Safety net: release any frozen stock if an approved application still has open tasks.
                var openTasks = new List<DeliveryTaskRow>();
                await using (var taskCommand = DbUtil.Command(connection,
                    """
                    SELECT id, application_id, task_type, status, source_json, target_json, target_block,
                           item_id, quantity, broker_message_id, attempts, last_error, created_at, updated_at,
                           claimed_at, completed_at
                    FROM delivery_tasks WHERE application_id=$app AND status IN ('queued','claimed','in_transit')
                    """, transaction, ("$app", app.Id)))
                await using (var taskReader = await taskCommand.ExecuteReaderAsync(cancellationToken))
                {
                    while (await taskReader.ReadAsync(cancellationToken)) openTasks.Add(TaskReader.ReadDelivery(taskReader));
                }
                foreach (var openTask in openTasks)
                {
                    var taskSource = ApplicationReader.Location(openTask.SourceJson, "source");
                    await _inventory.ReleaseAsync(connection, transaction, taskSource, openTask.ItemId, openTask.Quantity,
                        app.Id, openTask.Id, $"app:{app.Id}:task:{openTask.Id}:termination-release", adminId,
                        "termination_release", cancellationToken);
                    await DbUtil.ExecuteAsync(connection,
                        "UPDATE delivery_tasks SET status='cancelled', updated_at=$now WHERE id=$id",
                        transaction, ("$now", now), ("$id", openTask.Id));
                }

                await DbUtil.ExecuteAsync(connection,
                    """
                    UPDATE applications SET status='cancelled', previous_status=NULL, version=version+1, updated_at=$now
                    WHERE id=$id
                    """,
                    transaction, ("$now", now), ("$id", app.Id));
                await DbUtil.ExecuteAsync(connection,
                    """
                    UPDATE termination_requests SET status='approved', decided_by=$admin, decided_at=$now, stage='completed'
                    WHERE id=$id
                    """,
                    transaction, ("$admin", adminId), ("$now", now), ("$id", terminationId));
                await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "terminated_before_dispatch",
                    app.Status, ApplicationStatus.Cancelled, AdminActor, adminId, new { terminationId, reason }, cancellationToken);
            }
            else if (effectiveStatus is ApplicationStatus.Dispatched or ApplicationStatus.Executing)
            {
                var task = await TaskReader.LoadLatestDeliveryAsync(connection, app.Id, transaction, cancellationToken);
                taskId = task?.Id;
                await DbUtil.ExecuteAsync(connection,
                    """
                    UPDATE applications SET status='terminating', previous_status=$previous, version=version+1, updated_at=$now
                    WHERE id=$id
                    """,
                    transaction, ("$previous", effectiveStatus), ("$now", now), ("$id", app.Id));
                await DbUtil.ExecuteAsync(connection,
                    """
                    UPDATE termination_requests SET status='approved', decided_by=$admin, decided_at=$now, stage='stopping'
                    WHERE id=$id
                    """,
                    transaction, ("$admin", adminId), ("$now", now), ("$id", terminationId));
                await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "termination_approved",
                    app.Status, ApplicationStatus.Terminating, AdminActor, adminId,
                    new { terminationId, taskId, reason }, cancellationToken);
                publishStop = true;
            }
            else
            {
                throw new ApiException(409, "invalid_state", $"当前状态 {app.Status} 不允许批准终止。");
            }

            await ApplicationReader.WriteAuditAsync(connection, transaction, AdminActor, adminId, "termination.approve",
                "termination_request", terminationId, new { reason }, ip, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        if (publishStop)
        {
            await using var connection = await _db.OpenAsync(cancellationToken);
            await TryPublishStopAsync(connection, applicationId, stopReason, $"termination:{terminationId}:stop", cancellationToken, terminationId, taskId);
        }

        return await GetApplicationAsync(applicationId, cancellationToken);
    }

    private async Task TryPublishStopAsync(
        SqliteConnection connection,
        string applicationId,
        string reason,
        string dedupKey,
        CancellationToken cancellationToken,
        string? terminationId = null,
        string? taskId = null)
    {
        var app = await ApplicationReader.LoadAsync(connection, applicationId, null, cancellationToken);
        if (app is null) return;
        var source = ApplicationReader.Location(app.SourceJson, "source");
        var target = ApplicationReader.Location(app.TargetJson, "target");
        var request = new QueuePublishRequest(
            QueueTypes.Stop,
            100,
            PartitionKey(source),
            applicationId,
            taskId,
            source.ServerId,
            source,
            target,
            new { applicationId, terminationId, taskId, reason, itemId = app.ItemId, quantity = app.Quantity },
            dedupKey);
        try
        {
            var response = await _queue.PublishAsync(request, cancellationToken);
            if (terminationId is not null)
            {
                await DbUtil.ExecuteAsync(connection,
                    "UPDATE termination_requests SET broker_message_id=$broker WHERE id=$id",
                    null, ("$broker", response.Id), ("$id", terminationId));
            }
        }
        catch (Exception ex) when (ex is QueueException or HttpRequestException)
        {
            await ApplicationReader.WriteAlertAsync(connection, null, "error", "queue_publish_failed",
                "终止消息发布失败：" + ex.Message, applicationId, taskId, cancellationToken);
        }
    }

    public async Task<ApplicationDto> RejectTerminationAsync(
        string terminationId,
        string adminId,
        string? reason,
        string? ip = null,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var termination = await ApplicationReader.LoadTerminationAsync(connection, terminationId, transaction, cancellationToken)
                          ?? throw new ApiException(404, "termination_not_found", "终止申请不存在。");
        if (termination.Status != "pending")
            throw new ApiException(409, "invalid_state", $"终止申请状态 {termination.Status} 不允许拒绝。");

        var now = Clock.Now;
        await DbUtil.ExecuteAsync(connection,
            """
            UPDATE termination_requests SET status='rejected', decided_by=$admin, decided_at=$now, stage='rejected'
            WHERE id=$id
            """,
            transaction, ("$admin", adminId), ("$now", now), ("$id", terminationId));
        await ApplicationReader.WriteEventAsync(connection, transaction, termination.ApplicationId, "termination_rejected",
            null, null, AdminActor, adminId, new { terminationId, reason }, cancellationToken);
        await ApplicationReader.WriteAuditAsync(connection, transaction, AdminActor, adminId, "termination.reject",
            "termination_request", terminationId, new { reason }, ip, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetApplicationAsync(termination.ApplicationId, cancellationToken);
    }

    public async Task<ApplicationDto> HandleStopReportAsync(
        string applicationId,
        BotStopReportRequest request,
        string botServerId,
        CancellationToken cancellationToken = default)
    {
        var recoveryTasks = new List<RecoveryTaskRow>();
        string? stopBrokerMessageId = null;
        await using (var connection = await _db.OpenAsync(cancellationToken))
        await using (var transaction = connection.BeginTransaction(deferred: false))
        {
            var app = await ApplicationReader.LoadAsync(connection, applicationId, transaction, cancellationToken)
                      ?? throw new ApiException(404, "application_not_found", "申请不存在。");
            if (app.Status != ApplicationStatus.Terminating)
                throw new ApiException(409, "invalid_state", $"申请状态 {app.Status} 不是 terminating。");
            var source = ApplicationReader.Location(app.SourceJson, "source");
            if (!string.Equals(source.ServerId, botServerId, StringComparison.OrdinalIgnoreCase))
                throw new ApiException(403, "forbidden", "Bot 无权操作该申请。");

            var task = await TaskReader.LoadLatestDeliveryAsync(connection, app.Id, transaction, cancellationToken);
            var totalQty = task?.Quantity ?? app.Quantity;
            var taskSource = task is null ? source : ApplicationReader.Location(task.SourceJson, "source");
            var taskItem = task?.ItemId ?? app.ItemId;
            var movedTotal = request.MovedItems?.Sum(x => x.Quantity) ?? 0;
            if (movedTotal < 0 || movedTotal > totalQty)
                throw new ApiException(400, "invalid_moved_quantity", "movedItems 数量不合法。");

            var termination = await LoadLatestApprovedTerminationAsync(connection, app.Id, transaction, cancellationToken);
            stopBrokerMessageId = termination?.BrokerMessageId;
            var now = Clock.Now;

            if (movedTotal < totalQty)
            {
                await _inventory.ReleaseAsync(connection, transaction, taskSource, taskItem, totalQty - movedTotal,
                    app.Id, task?.Id, $"termination:{termination?.Id ?? app.Id}:release-unmoved", "bot",
                    "stop_release", cancellationToken);
            }

            if (movedTotal == 0)
            {
                await DbUtil.ExecuteAsync(connection,
                    "UPDATE applications SET status='terminated', previous_status=NULL, version=version+1, updated_at=$now WHERE id=$id",
                    transaction, ("$now", now), ("$id", app.Id));
                if (termination is not null)
                {
                    await DbUtil.ExecuteAsync(connection,
                        "UPDATE termination_requests SET stage='completed', decided_at=COALESCE(decided_at,$now) WHERE id=$id",
                        transaction, ("$now", now), ("$id", termination.Id));
                }
                await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "stop_reported",
                    ApplicationStatus.Terminating, ApplicationStatus.Terminated, "bot", botServerId,
                    new { movedItems = Array.Empty<object>(), note = request.Note }, cancellationToken);
            }
            else
            {
                foreach (var moved in request.MovedItems!)
                {
                    if (moved.Quantity <= 0) continue;
                    Validation.Location(moved.ActualLocation, "movedItems.actualLocation");
                    var normalizedMoved = moved with
                    {
                        ItemId = Normalization.ItemId(moved.ItemId),
                        ActualLocation = Normalization.Location(moved.ActualLocation)
                    };
                    var recoveryId = Ids.New("RCV");
                    await DbUtil.ExecuteAsync(connection,
                        """
                        INSERT INTO recovery_tasks(id, application_id, origin_task_id, status, source_json, target_json,
                            item_id, moved_qty, recovered_qty, missing_qty, broker_message_id, attempts, last_error,
                            created_at, updated_at, completed_at)
                        VALUES($id,$app,$origin,'pending',$source,$target,$item,$qty,0,0,NULL,0,NULL,$now,$now,NULL)
                        """,
                        transaction,
                        ("$id", recoveryId), ("$app", app.Id), ("$origin", task?.Id ?? "unknown"),
                        ("$source", AppJson.Serialize(normalizedMoved.ActualLocation)), ("$target", AppJson.Serialize(taskSource)),
                        ("$item", normalizedMoved.ItemId), ("$qty", normalizedMoved.Quantity), ("$now", now));
                    recoveryTasks.Add(new RecoveryTaskRow(recoveryId, app.Id, task?.Id ?? "unknown", "pending",
                        AppJson.Serialize(normalizedMoved.ActualLocation), AppJson.Serialize(taskSource), normalizedMoved.ItemId,
                        normalizedMoved.Quantity, 0, 0, null, 0, null, now, now, null));
                }
                await DbUtil.ExecuteAsync(connection,
                    "UPDATE applications SET status='recycling', previous_status=NULL, version=version+1, updated_at=$now WHERE id=$id",
                    transaction, ("$now", now), ("$id", app.Id));
                if (termination is not null)
                {
                    await DbUtil.ExecuteAsync(connection,
                        "UPDATE termination_requests SET stage='reported', decided_at=COALESCE(decided_at,$now) WHERE id=$id",
                        transaction, ("$now", now), ("$id", termination.Id));
                }
                await ApplicationReader.WriteEventAsync(connection, transaction, app.Id, "stop_reported",
                    ApplicationStatus.Terminating, ApplicationStatus.Recycling, "bot", botServerId,
                    new { movedItems = request.MovedItems, note = request.Note }, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(stopBrokerMessageId))
        {
            try
            {
                await _queue.AckAsync(new QueueAckRequest(stopBrokerMessageId, botServerId, "stop_reported"), cancellationToken);
            }
            catch (QueueException)
            {
                // The lease will expire if the queue is temporarily unavailable.
            }
        }

        // Publish recovery work outside the transaction; failures leave tasks retryable.
        await using (var connection = await _db.OpenAsync(cancellationToken))
        {
            foreach (var recovery in recoveryTasks)
            {
                var actual = ApplicationReader.Location(recovery.SourceJson, "source");
                var requestMessage = new QueuePublishRequest(
                    QueueTypes.Recovery,
                    80,
                    PartitionKey(actual),
                    recovery.ApplicationId,
                    recovery.Id,
                    actual.ServerId,
                    actual,
                    ApplicationReader.Location(recovery.TargetJson, "target"),
                    new { recoveryTaskId = recovery.Id, applicationId = recovery.ApplicationId, itemId = recovery.ItemId, quantity = recovery.MovedQty },
                    $"recovery:{recovery.Id}");
                try
                {
                    var published = await _queue.PublishAsync(requestMessage, cancellationToken);
                    await DbUtil.ExecuteAsync(connection,
                        "UPDATE recovery_tasks SET broker_message_id=$broker, attempts=1, updated_at=$now WHERE id=$id",
                        null, ("$broker", published.Id), ("$now", Clock.Now), ("$id", recovery.Id));
                }
                catch (Exception ex) when (ex is QueueException or HttpRequestException)
                {
                    await ApplicationReader.WriteAlertAsync(connection, null, "error", "queue_publish_failed",
                        "回收消息发布失败：" + ex.Message, recovery.ApplicationId, recovery.Id, cancellationToken);
                }
            }
        }

        return await GetApplicationAsync(applicationId, cancellationToken);
    }

    private static async Task<TerminationRow?> LoadLatestApprovedTerminationAsync(
        SqliteConnection connection,
        string applicationId,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = DbUtil.Command(connection,
            """
            SELECT id, application_id, reason, requested_by_type, requested_by, status,
                   decided_by, decided_at, stage, created_at, broker_message_id
            FROM termination_requests WHERE application_id=$app AND status IN ('approved','processing')
            ORDER BY created_at DESC LIMIT 1
            """,
            transaction, ("$app", applicationId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ApplicationReader.ReadTermination(reader);
    }

    public async Task<ApplicationDto> GetApplicationAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        var row = await ApplicationReader.LoadAsync(connection, id, null, cancellationToken)
                  ?? throw new ApiException(404, "application_not_found", "申请不存在。");
        return await ApplicationReader.MapAsync(connection, row, includeEvents: true, cancellationToken: cancellationToken);
    }

    public static string PartitionKey(LocationDto location) =>
        $"container:{location.ServerId}:{location.Dimension}:{location.X}:{location.Y}:{location.Z}:{Normalization.ContainerType(location.ContainerType)}";
}
