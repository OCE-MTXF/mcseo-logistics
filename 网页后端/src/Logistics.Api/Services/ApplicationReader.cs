using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Contracts;
using Microsoft.Data.Sqlite;

namespace Logistics.Api.Services;

public sealed record AppRow(
    string Id,
    string GameId,
    string Requirement,
    string ItemId,
    int Quantity,
    string SourceJson,
    string TargetJson,
    string? TargetBlock,
    string Status,
    string? PreviousStatus,
    int Version,
    string? RejectReason,
    string CreatedAt,
    string UpdatedAt,
    string? ApprovedAt,
    string? ApprovedBy);

public sealed record ChangeRow(
    string Id,
    string ApplicationId,
    string OldTargetJson,
    string NewTargetJson,
    int OldQuantity,
    int NewQuantity,
    string Status,
    string? RejectReason,
    string RequestedBy,
    string RequestedAt,
    string? DecidedBy,
    string? DecidedAt,
    string? BotConfirmedAt,
    string? BrokerMessageId);

public sealed record TerminationRow(
    string Id,
    string ApplicationId,
    string Reason,
    string RequestedByType,
    string RequestedBy,
    string Status,
    string? DecidedBy,
    string? DecidedAt,
    string Stage,
    string CreatedAt,
    string? BrokerMessageId);

public static class ApplicationReader
{
    private const string ActiveChange = "status IN ('pending','awaiting_bot')";
    private const string ActiveTermination = "status IN ('pending','approved') AND stage NOT IN ('completed','rejected','force_terminated')";
    private const int ItemLookupBatchSize = 256;

    public static async Task<List<ApplicationDto>> LoadListAsync(
        SqliteConnection connection,
        string? gameId,
        string? status,
        CancellationToken cancellationToken)
    {
        // Indexed top-one lookups keep history out of the result and avoid issuing commands per application.
        var sql =
            $"""
            SELECT a.id, a.game_id, a.requirement, a.item_id, a.quantity, a.source_json, a.target_json,
                   a.target_block, a.status, a.previous_status, a.version, a.reject_reason,
                   a.created_at, a.updated_at, a.approved_at, a.approved_by,
                   c.id, c.application_id, c.old_target_json, c.new_target_json, c.old_quantity, c.new_quantity,
                   c.status, c.reject_reason, c.requested_by, c.requested_at, c.decided_by, c.decided_at,
                   c.bot_confirmed_at, c.broker_message_id,
                   t.id, t.application_id, t.reason, t.requested_by_type, t.requested_by, t.status,
                   t.decided_by, t.decided_at, t.stage, t.created_at, t.broker_message_id
            FROM applications a
            LEFT JOIN change_requests c ON c.id = (
                SELECT id FROM change_requests WHERE application_id=a.id AND {ActiveChange}
                ORDER BY requested_at DESC LIMIT 1
            )
            LEFT JOIN termination_requests t ON t.id = (
                SELECT id FROM termination_requests WHERE application_id=a.id AND {ActiveTermination}
                ORDER BY created_at DESC LIMIT 1
            )
            WHERE 1=1
            """;
        var parameters = new List<(string, object?)>(2);
        if (!string.IsNullOrWhiteSpace(gameId))
        {
            sql += " AND a.game_id=$game";
            parameters.Add(("$game", gameId));
        }
        if (!string.IsNullOrWhiteSpace(status))
        {
            sql += " AND a.status=$status";
            parameters.Add(("$status", status));
        }
        sql += " ORDER BY a.created_at DESC";

        const int ChangeOffset = 16;
        const int TerminationOffset = 30;
        var rows = new List<(AppRow Application, ChangeRow? Change, TerminationRow? Termination)>();
        var normalizedItems = new Dictionary<string, string>(StringComparer.Ordinal);
        Dictionary<string, string> itemNames;
        await using (var transaction = connection.BeginTransaction(deferred: true))
        {
            await using (var command = DbUtil.Command(connection, sql, transaction, parameters.ToArray()))
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    var application = ReadRow(reader);
                    rows.Add((application,
                        reader.IsDBNull(ChangeOffset) ? null : ReadChange(reader, ChangeOffset),
                        reader.IsDBNull(TerminationOffset) ? null : ReadTermination(reader, TerminationOffset)));
                    if (!normalizedItems.ContainsKey(application.ItemId))
                        normalizedItems.Add(application.ItemId, Normalization.ItemId(application.ItemId));
                }
            }

            itemNames = await LoadItemNamesAsync(connection, transaction, normalizedItems.Values, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var result = new List<ApplicationDto>(rows.Count);
        foreach (var (row, change, termination) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var itemName = itemNames.GetValueOrDefault(normalizedItems[row.ItemId], row.ItemId);
            result.Add(Map(row, itemName, Array.Empty<ApplicationEventDto>(), change, termination));
        }
        return result;
    }

    private static async Task<Dictionary<string, string>> LoadItemNamesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IEnumerable<string> itemKeys,
        CancellationToken cancellationToken)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var batch in itemKeys.Distinct(StringComparer.Ordinal).Chunk(ItemLookupBatchSize))
        {
            var parameters = new (string Name, object? Value)[batch.Length];
            for (var index = 0; index < batch.Length; index++)
                parameters[index] = ($"$item{index}", batch[index]);

            var placeholders = string.Join(",", parameters.Select(parameter => parameter.Name));
            await using var command = DbUtil.Command(connection,
                $"SELECT item_key, display_name FROM items WHERE item_key IN ({placeholders})", transaction, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                names.Add(reader.GetString(0), reader.GetString(1));
        }
        return names;
    }


    public static async Task<AppRow?> LoadAsync(
        SqliteConnection connection,
        string id,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        await using var command = DbUtil.Command(connection,
            """
            SELECT id, game_id, requirement, item_id, quantity, source_json, target_json, target_block,
                   status, previous_status, version, reject_reason, created_at, updated_at, approved_at, approved_by
            FROM applications WHERE id=$id
            """,
            transaction, ("$id", id));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadRow(reader);
    }

    public static AppRow ReadRow(SqliteDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4),
        reader.GetString(5), reader.GetString(6), reader.GetNullableString(7), reader.GetString(8),
        reader.GetNullableString(9), reader.GetInt32(10), reader.GetNullableString(11), reader.GetString(12),
        reader.GetString(13), reader.GetNullableString(14), reader.GetNullableString(15));

    public static LocationDto Location(string json, string field)
    {
        var location = AppJson.Deserialize<LocationDto>(json);
        if (location is null)
            throw new ApiException(500, "data_integrity_error", $"字段 {field} 数据损坏。");
        return location;
    }

    public static async Task<ApplicationDto> MapAsync(
        SqliteConnection connection,
        AppRow row,
        bool includeEvents = true,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ApplicationEventDto> events = includeEvents
            ? await LoadEventsAsync(connection, row.Id, transaction, cancellationToken)
            : Array.Empty<ApplicationEventDto>();
        var change = await LoadActiveChangeAsync(connection, row.Id, transaction, cancellationToken);
        var termination = await LoadActiveTerminationAsync(connection, row.Id, transaction, cancellationToken);
        var itemDisplayName = await GetItemDisplayNameAsync(connection, row.ItemId, transaction, cancellationToken);
        return Map(row, itemDisplayName, events, change, termination);
    }

    private static ApplicationDto Map(
        AppRow row, string itemDisplayName, IReadOnlyList<ApplicationEventDto> events, ChangeRow? change, TerminationRow? termination) => new(
        row.Id, row.GameId, row.Requirement, row.ItemId, itemDisplayName, row.Quantity,
        Location(row.SourceJson, "source"), Location(row.TargetJson, "target"), row.TargetBlock,
        row.Status, row.PreviousStatus, row.Version, row.RejectReason, row.CreatedAt, row.UpdatedAt,
        row.ApprovedAt, row.ApprovedBy, events,
        change is null ? null : MapChange(change), termination is null ? null : MapTermination(termination));

    public static async Task<List<ApplicationEventDto>> LoadEventsAsync(
        SqliteConnection connection,
        string applicationId,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var result = new List<ApplicationEventDto>();
        await using var command = DbUtil.Command(connection,
            """
            SELECT id, event_type, from_status, to_status, actor_type, actor_id, details_json, created_at
            FROM application_events WHERE application_id=$id ORDER BY id ASC
            """,
            transaction, ("$id", applicationId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new ApplicationEventDto(
                reader.GetInt64(0), reader.GetString(1), reader.GetNullableString(2), reader.GetNullableString(3),
                reader.GetString(4), reader.GetString(5), reader.GetNullableString(6), reader.GetString(7)));
        }
        return result;
    }

    public static async Task<ChangeRow?> LoadChangeAsync(
        SqliteConnection connection,
        string id,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        await using var command = DbUtil.Command(connection,
            """
            SELECT id, application_id, old_target_json, new_target_json, old_quantity, new_quantity,
                   status, reject_reason, requested_by, requested_at, decided_by, decided_at, bot_confirmed_at, broker_message_id
            FROM change_requests WHERE id=$id
            """,
            transaction, ("$id", id));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadChange(reader);
    }

    public static ChangeRow ReadChange(SqliteDataReader reader, int offset = 0) => new(
        reader.GetString(offset), reader.GetString(offset + 1), reader.GetString(offset + 2), reader.GetString(offset + 3), reader.GetInt32(offset + 4),
        reader.GetInt32(offset + 5), reader.GetString(offset + 6), reader.GetNullableString(offset + 7), reader.GetString(offset + 8),
        reader.GetString(offset + 9), reader.GetNullableString(offset + 10), reader.GetNullableString(offset + 11),
        reader.GetNullableString(offset + 12), reader.GetNullableString(offset + 13));

    public static ChangeRequestDto MapChange(ChangeRow row) => new(
        row.Id, row.ApplicationId, Location(row.OldTargetJson, "oldTarget"), Location(row.NewTargetJson, "newTarget"),
        row.OldQuantity, row.NewQuantity, row.Status, row.RejectReason, row.RequestedAt, row.DecidedAt, row.BotConfirmedAt);

    public static async Task<ChangeRow?> LoadActiveChangeAsync(
        SqliteConnection connection,
        string applicationId,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        await using var command = DbUtil.Command(connection,
            $"""
            SELECT id, application_id, old_target_json, new_target_json, old_quantity, new_quantity,
                   status, reject_reason, requested_by, requested_at, decided_by, decided_at, bot_confirmed_at, broker_message_id
            FROM change_requests
            WHERE application_id=$id AND {ActiveChange}
            ORDER BY requested_at DESC LIMIT 1
            """,
            transaction, ("$id", applicationId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadChange(reader);
    }

    public static async Task<TerminationRow?> LoadTerminationAsync(
        SqliteConnection connection,
        string id,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        await using var command = DbUtil.Command(connection,
            """
            SELECT id, application_id, reason, requested_by_type, requested_by, status,
                   decided_by, decided_at, stage, created_at, broker_message_id
            FROM termination_requests WHERE id=$id
            """,
            transaction, ("$id", id));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadTermination(reader);
    }

    public static TerminationRow ReadTermination(SqliteDataReader reader, int offset = 0) => new(
        reader.GetString(offset), reader.GetString(offset + 1), reader.GetString(offset + 2), reader.GetString(offset + 3), reader.GetString(offset + 4),
        reader.GetString(offset + 5), reader.GetNullableString(offset + 6), reader.GetNullableString(offset + 7), reader.GetString(offset + 8),
        reader.GetString(offset + 9), reader.GetNullableString(offset + 10));

    public static TerminationRequestDto MapTermination(TerminationRow row) => new(
        row.Id, row.ApplicationId, row.Reason, row.RequestedByType, row.Status, row.Stage, row.CreatedAt, row.DecidedAt);

    public static async Task<TerminationRow?> LoadActiveTerminationAsync(
        SqliteConnection connection,
        string applicationId,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        await using var command = DbUtil.Command(connection,
            $"""
            SELECT id, application_id, reason, requested_by_type, requested_by, status,
                   decided_by, decided_at, stage, created_at, broker_message_id
            FROM termination_requests
            WHERE application_id=$id AND {ActiveTermination}
            ORDER BY created_at DESC LIMIT 1
            """,
            transaction, ("$id", applicationId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return ReadTermination(reader);
    }

    public static async Task<string> GetItemDisplayNameAsync(
        SqliteConnection connection,
        string itemId,
        SqliteTransaction? transaction = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedItem = Normalization.ItemId(itemId);
        var value = await DbUtil.ScalarAsync(connection,
            "SELECT display_name FROM items WHERE item_key=$id", transaction, ("$id", normalizedItem));
        return value as string ?? itemId;
    }

    public static async Task WriteEventAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string applicationId,
        string eventType,
        string? fromStatus,
        string? toStatus,
        string actorType,
        string actorId,
        object? details = null,
        CancellationToken cancellationToken = default)
    {
        await DbUtil.ExecuteAsync(connection,
            """
            INSERT INTO application_events(application_id, event_type, from_status, to_status, actor_type, actor_id, details_json, created_at)
            VALUES($app,$type,$from,$to,$actorType,$actorId,$details,$now)
            """,
            transaction,
            ("$app", applicationId), ("$type", eventType), ("$from", fromStatus), ("$to", toStatus),
            ("$actorType", actorType), ("$actorId", actorId),
            ("$details", details is null ? null : AppJson.Serialize(details)), ("$now", Clock.Now));
    }

    public static async Task WriteAuditAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string actorType,
        string actorId,
        string action,
        string? subjectType,
        string? subjectId,
        object? details = null,
        string? ip = null,
        CancellationToken cancellationToken = default)
    {
        await DbUtil.ExecuteAsync(connection,
            """
            INSERT INTO audit_logs(actor_type, actor_id, action, subject_type, subject_id, details_json, ip, created_at)
            VALUES($actorType,$actorId,$action,$subjectType,$subjectId,$details,$ip,$now)
            """,
            transaction,
            ("$actorType", actorType), ("$actorId", actorId), ("$action", action),
            ("$subjectType", subjectType), ("$subjectId", subjectId),
            ("$details", details is null ? null : AppJson.Serialize(details)),
            ("$ip", ip), ("$now", Clock.Now));
    }

    public static async Task WriteAlertAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string level,
        string code,
        string message,
        string? applicationId = null,
        string? taskId = null,
        CancellationToken cancellationToken = default)
    {
        await DbUtil.ExecuteAsync(connection,
            """
            INSERT INTO alerts(level, code, message, application_id, task_id, acknowledged, created_at)
            VALUES($level,$code,$message,$app,$task,0,$now)
            """,
            transaction,
            ("$level", level), ("$code", code), ("$message", message),
            ("$app", applicationId), ("$task", taskId), ("$now", Clock.Now));
    }
}
