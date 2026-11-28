using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Contracts;
using Microsoft.Data.Sqlite;

namespace Logistics.Api.Services;

public sealed class ApplicationService
{
    private readonly Db _db;

    public ApplicationService(Db db)
    {
        _db = db;
    }

    public async Task<ApplicationDto> CreateAsync(ApplicationCreateRequest request, CancellationToken cancellationToken = default)
    {
        var gameId = Validation.Required(request.GameId, "gameId");
        var requirement = Validation.Required(request.Requirement, "requirement");
        var itemId = Normalization.ItemId(Validation.Required(request.ItemId, "itemId"));
        Validation.Positive(request.Quantity, "quantity");
        Validation.Location(request.Source, "source");
        Validation.Location(request.Target, "target");

        await using var connection = await _db.OpenAsync(cancellationToken);

        var id = Ids.New("APP");
        var now = Clock.Now;
        var sourceJson = AppJson.Serialize(request.Source);
        var targetJson = AppJson.Serialize(request.Target);

        await using var transaction = connection.BeginTransaction();
        await EnsureItemObtainableAsync(connection, itemId, cancellationToken, transaction);
        await DbUtil.ExecuteAsync(connection,
            """
            INSERT INTO applications(id, game_id, requirement, item_id, quantity, source_json, target_json,
                target_block, status, previous_status, version, reject_reason, created_at, updated_at, approved_at, approved_by)
            VALUES($id,$game,$requirement,$item,$quantity,$source,$target,$targetBlock,'pending_approval',NULL,1,NULL,$now,$now,NULL,NULL)
            """,
            transaction,
            ("$id", id), ("$game", gameId), ("$requirement", requirement), ("$item", itemId),
            ("$quantity", request.Quantity), ("$source", sourceJson), ("$target", targetJson),
            ("$targetBlock", string.IsNullOrWhiteSpace(request.TargetBlock) ? null : request.TargetBlock.Trim()),
            ("$now", now));
        await ApplicationReader.WriteEventAsync(connection, transaction, id, "submitted", null,
            ApplicationStatus.PendingApproval, "game", gameId, new { request.Requirement, request.Quantity }, cancellationToken);
        var row = await ApplicationReader.LoadAsync(connection, id, transaction, cancellationToken)
            ?? throw new InvalidOperationException("The application insert did not produce a row.");
        var result = await ApplicationReader.MapAsync(connection, row, transaction: transaction, cancellationToken: cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<List<ApplicationDto>> ListAsync(string gameId, string? status = null, bool admin = false, CancellationToken cancellationToken = default)
    {
        if (!admin && string.IsNullOrWhiteSpace(gameId))
            throw new ApiException(400, "validation_error", "字段 gameId 不能为空。");

        await using var connection = await _db.OpenAsync(cancellationToken);
        return await ApplicationReader.LoadListAsync(connection, gameId, status, cancellationToken);
    }

    public async Task<ApplicationDto> GetAsync(string id, string? gameId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenAsync(cancellationToken);
        var row = await ApplicationReader.LoadAsync(connection, id, null, cancellationToken);
        if (row is null) throw new ApiException(404, "application_not_found", "申请不存在。");
        if (!string.IsNullOrWhiteSpace(gameId) && !string.Equals(row.GameId, gameId, StringComparison.Ordinal))
            throw new ApiException(404, "application_not_found", "申请不存在。");
        return await ApplicationReader.MapAsync(connection, row, includeEvents: true, cancellationToken: cancellationToken);
    }

    public async Task<ApplicationDto> GetRequiredAsync(string id, string? gameId, CancellationToken cancellationToken = default)
    {
        return await GetAsync(id, gameId, cancellationToken);
    }

    public async Task<ApplicationDto> UpdateAsync(string id, ApplicationUpdateRequest request, CancellationToken cancellationToken = default)
    {
        var gameId = Validation.Required(request.GameId, "gameId");
        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();
        var row = await ApplicationReader.LoadAsync(connection, id, transaction, cancellationToken);
        if (row is null || !string.Equals(row.GameId, gameId, StringComparison.Ordinal))
            throw new ApiException(404, "application_not_found", "申请不存在。");
        if (row.Status is not (ApplicationStatus.PendingApproval or ApplicationStatus.Approved))
            throw new ApiException(409, "invalid_state", $"当前状态 {row.Status} 不允许修改。");

        var targetJson = row.TargetJson;
        if (request.Target is not null)
        {
            Validation.Location(request.Target, "target");
            targetJson = AppJson.Serialize(request.Target);
        }
        var quantity = row.Quantity;
        if (request.Quantity.HasValue)
        {
            Validation.Positive(request.Quantity.Value, "quantity");
            quantity = request.Quantity.Value;
        }
        var targetBlock = request.TargetBlock is null ? row.TargetBlock : request.TargetBlock;
        if (row.Quantity == quantity && row.TargetJson == targetJson && row.TargetBlock == targetBlock)
            throw new ApiException(400, "no_changes", "没有需要更新的字段。");

        await DbUtil.ExecuteAsync(connection,
            """
            UPDATE applications SET target_json=$target, quantity=$quantity, target_block=$targetBlock,
                version=version+1, updated_at=$now WHERE id=$id
            """,
            transaction,
            ("$target", targetJson), ("$quantity", quantity), ("$targetBlock", targetBlock),
            ("$now", Clock.Now), ("$id", id));
        await ApplicationReader.WriteEventAsync(connection, transaction, id, "updated", row.Status, row.Status,
            "game", gameId, new { quantity, target = AppJson.Deserialize<LocationDto>(targetJson) }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetRequiredAsync(id, gameId, cancellationToken);
    }

    public async Task<ApplicationDto> CancelAsync(string id, string? gameId, CancellationToken cancellationToken = default)
    {
        gameId = Validation.Required(gameId, "gameId");
        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();
        var row = await ApplicationReader.LoadAsync(connection, id, transaction, cancellationToken);
        if (row is null || !string.Equals(row.GameId, gameId, StringComparison.Ordinal))
            throw new ApiException(404, "application_not_found", "申请不存在。");
        if (row.Status is not (ApplicationStatus.PendingApproval or ApplicationStatus.Approved))
            throw new ApiException(409, "invalid_state", $"当前状态 {row.Status} 不允许取消。");

        await DbUtil.ExecuteAsync(connection,
            "UPDATE applications SET status='cancelled', previous_status=NULL, version=version+1, updated_at=$now WHERE id=$id",
            transaction, ("$now", Clock.Now), ("$id", id));
        await ApplicationReader.WriteEventAsync(connection, transaction, id, "cancelled", row.Status,
            ApplicationStatus.Cancelled, "game", gameId, null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetRequiredAsync(id, gameId, cancellationToken);
    }

    public async Task<ApplicationDto> RequestChangeAsync(string id, ChangeCreateRequest request, CancellationToken cancellationToken = default)
    {
        var gameId = Validation.Required(request.GameId, "gameId");
        Validation.Location(request.NewTarget, "newTarget");
        if (request.NewQuantity.HasValue) Validation.Positive(request.NewQuantity.Value, "newQuantity");

        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();
        var row = await ApplicationReader.LoadAsync(connection, id, transaction, cancellationToken);
        if (row is null || !string.Equals(row.GameId, gameId, StringComparison.Ordinal))
            throw new ApiException(404, "application_not_found", "申请不存在。");
        if (row.Status is not (ApplicationStatus.Dispatched or ApplicationStatus.Executing))
            throw new ApiException(409, "invalid_state", $"当前状态 {row.Status} 不允许发起变更。");

        var active = await ApplicationReader.LoadActiveChangeAsync(connection, id, transaction, cancellationToken);
        if (active is not null)
            throw new ApiException(409, "change_exists", "已存在待处理的变更申请。");

        var newQuantity = request.NewQuantity ?? row.Quantity;
        var newTargetJson = AppJson.Serialize(request.NewTarget);
        if (newQuantity == row.Quantity && newTargetJson == row.TargetJson)
            throw new ApiException(400, "no_changes", "新目标与当前目标相同。");

        var changeId = Ids.New("CHG");
        var previousStatus = row.Status;
        await DbUtil.ExecuteAsync(connection,
            """
            INSERT INTO change_requests(id, application_id, old_target_json, new_target_json, old_quantity, new_quantity,
                status, reject_reason, requested_by, requested_at, decided_by, decided_at, bot_confirmed_at, broker_message_id)
            VALUES($id,$app,$oldTarget,$newTarget,$oldQty,$newQty,'pending',NULL,$requestedBy,$now,NULL,NULL,NULL,NULL)
            """,
            transaction,
            ("$id", changeId), ("$app", id), ("$oldTarget", row.TargetJson), ("$newTarget", newTargetJson),
            ("$oldQty", row.Quantity), ("$newQty", newQuantity), ("$requestedBy", gameId), ("$now", Clock.Now));
        await DbUtil.ExecuteAsync(connection,
            "UPDATE applications SET status='change_pending', previous_status=$previous, version=version+1, updated_at=$now WHERE id=$id",
            transaction, ("$previous", previousStatus), ("$now", Clock.Now), ("$id", id));
        await ApplicationReader.WriteEventAsync(connection, transaction, id, "change_requested", previousStatus,
            ApplicationStatus.ChangePending, "game", gameId, new { changeId, newQuantity, request.NewTarget }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetRequiredAsync(id, gameId, cancellationToken);
    }

    public async Task<ApplicationDto> RequestTerminationAsync(string id, TerminationCreateRequest request, CancellationToken cancellationToken = default)
    {
        var gameId = Validation.Required(request.GameId, "gameId");
        var reason = Validation.Required(request.Reason, "reason");

        await using var connection = await _db.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();
        var row = await ApplicationReader.LoadAsync(connection, id, transaction, cancellationToken);
        if (row is null || !string.Equals(row.GameId, gameId, StringComparison.Ordinal))
            throw new ApiException(404, "application_not_found", "申请不存在。");
        if (row.Status is ApplicationStatus.Completed or ApplicationStatus.Rejected or ApplicationStatus.Cancelled
            or ApplicationStatus.Terminated or ApplicationStatus.ExecutionFailed
            or ApplicationStatus.Terminating or ApplicationStatus.Recycling)
            throw new ApiException(409, "invalid_state", $"当前状态 {row.Status} 不允许申请终止。");

        var active = await ApplicationReader.LoadActiveTerminationAsync(connection, id, transaction, cancellationToken);
        if (active is not null)
            throw new ApiException(409, "termination_exists", "已存在待处理的终止申请。");

        var terminationId = Ids.New("TRM");
        await DbUtil.ExecuteAsync(connection,
            """
            INSERT INTO termination_requests(id, application_id, reason, requested_by_type, requested_by, status,
                decided_by, decided_at, stage, created_at, broker_message_id)
            VALUES($id,$app,$reason,'game',$requestedBy,'pending',NULL,NULL,'requested',$now,NULL)
            """,
            transaction,
            ("$id", terminationId), ("$app", id), ("$reason", reason), ("$requestedBy", gameId), ("$now", Clock.Now));
        await ApplicationReader.WriteEventAsync(connection, transaction, id, "termination_requested", row.Status,
            row.Status, "game", gameId, new { terminationId, reason }, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetRequiredAsync(id, gameId, cancellationToken);
    }

    public static async Task EnsureItemObtainableAsync(
        SqliteConnection connection, string itemId, CancellationToken cancellationToken, SqliteTransaction? transaction = null)
    {
        itemId = Normalization.ItemId(itemId);
        await using var command = DbUtil.Command(connection,
            """
            SELECT CASE
                WHEN o.action='allow' THEN 1
                WHEN o.action='deny' THEN 0
                ELSE i.base_obtainable
            END
            FROM items i LEFT JOIN item_filter_overrides o ON o.item_key=i.item_key
            WHERE i.item_key=$id
            """,
            transaction, ("$id", itemId));
        var value = await command.ExecuteScalarAsync(cancellationToken);
        if (value is null)
            throw new ApiException(400, "item_not_found", $"物品 {itemId} 不存在。");
        if (Convert.ToInt32(value) == 0)
            throw new ApiException(400, "item_not_obtainable", $"物品 {itemId} 当前不可申请。");
    }
}
