using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Contracts;
using Microsoft.Data.Sqlite;

namespace Logistics.Api.Services;

public sealed record StockSnapshot(
    string ServerId,
    string Dimension,
    int X,
    int Y,
    int Z,
    string ContainerType,
    string ItemId,
    int Reported,
    int Available,
    int Frozen,
    int Discrepancy,
    int Version);

public sealed record InventoryChange(int BeforeAvailable, int AfterAvailable, int BeforeFrozen, int AfterFrozen,
    int BeforeDiscrepancy, int AfterDiscrepancy);

public sealed class InventoryService
{
    private readonly Db _db;

    public InventoryService(Db db)
    {
        _db = db;
    }

    public async Task<StockSnapshot?> GetAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        LocationDto location,
        string itemId,
        CancellationToken cancellationToken = default)
    {
        var normalizedLocation = Normalization.Location(location);
        var normalizedItem = Normalization.ItemId(itemId);
        await using var command = DbUtil.Command(connection,
            """
            SELECT server_id, dimension, x, y, z, container_type, item_id,
                   reported_qty, available_qty, frozen_qty, discrepancy_qty, version
            FROM inventory_stock
            WHERE server_id=$server AND dimension=$dimension AND x=$x AND y=$y AND z=$z
              AND container_type=$container AND item_id=$item
            """,
            transaction,
            ("$server", normalizedLocation.ServerId), ("$dimension", normalizedLocation.Dimension),
            ("$x", normalizedLocation.X), ("$y", normalizedLocation.Y), ("$z", normalizedLocation.Z),
            ("$container", normalizedLocation.ContainerType), ("$item", normalizedItem));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new StockSnapshot(
            reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.GetInt32(4),
            reader.GetString(5), reader.GetString(6), reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9),
            reader.GetInt32(10), reader.GetInt32(11));
    }

    public async Task<InventoryChange> FreezeAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        LocationDto location,
        string itemId,
        int quantity,
        string? applicationId,
        string? taskId,
        string eventKey,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (quantity <= 0) throw new ApiException(400, "validation_error", "冻结数量必须大于 0。");
        itemId = Normalization.ItemId(itemId);
        location = Normalization.Location(location);
        var stock = await GetAsync(connection, transaction, location, itemId, cancellationToken);
        if (stock is null || stock.Available < quantity)
        {
            throw new ApiException(409, "insufficient_stock",
                $"库存不足：{itemId} 可用 {stock?.Available ?? 0}，需要 {quantity}。");
        }

        var afterAvailable = stock.Available - quantity;
        var afterFrozen = stock.Frozen + quantity;
        await UpdateStockAsync(connection, transaction, stock, afterAvailable, afterFrozen, stock.Discrepancy, cancellationToken);
        await InsertTransactionAsync(connection, transaction, eventKey, applicationId, taskId, itemId, "freeze",
            quantity, stock.Available, afterAvailable, stock.Frozen, afterFrozen, stock.Discrepancy, stock.Discrepancy,
            actor, cancellationToken);
        return new InventoryChange(stock.Available, afterAvailable, stock.Frozen, afterFrozen, stock.Discrepancy, stock.Discrepancy);
    }

    public async Task<InventoryChange?> ReleaseAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        LocationDto location,
        string itemId,
        int quantity,
        string? applicationId,
        string? taskId,
        string eventKey,
        string actor,
        string kind = "release",
        CancellationToken cancellationToken = default)
    {
        if (quantity <= 0) return null;
        itemId = Normalization.ItemId(itemId);
        location = Normalization.Location(location);
        var stock = await GetAsync(connection, transaction, location, itemId, cancellationToken);
        if (stock is null) return null;
        var release = Math.Min(quantity, stock.Frozen);
        if (release <= 0) return null;

        var afterAvailable = stock.Available + release;
        var afterFrozen = stock.Frozen - release;
        await UpdateStockAsync(connection, transaction, stock, afterAvailable, afterFrozen, stock.Discrepancy, cancellationToken);
        await InsertTransactionAsync(connection, transaction, eventKey, applicationId, taskId, itemId, kind,
            release, stock.Available, afterAvailable, stock.Frozen, afterFrozen, stock.Discrepancy, stock.Discrepancy,
            actor, cancellationToken);
        return new InventoryChange(stock.Available, afterAvailable, stock.Frozen, afterFrozen, stock.Discrepancy, stock.Discrepancy);
    }

    public async Task<InventoryChange?> ConsumeAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        LocationDto location,
        string itemId,
        int quantity,
        string? applicationId,
        string? taskId,
        string eventKey,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (quantity <= 0) return null;
        itemId = Normalization.ItemId(itemId);
        location = Normalization.Location(location);
        var stock = await GetAsync(connection, transaction, location, itemId, cancellationToken);
        if (stock is null) return null;
        var consumed = Math.Min(quantity, stock.Frozen);
        if (consumed <= 0) return null;

        var afterFrozen = stock.Frozen - consumed;
        await UpdateStockAsync(connection, transaction, stock, stock.Available, afterFrozen, stock.Discrepancy, cancellationToken);
        await InsertTransactionAsync(connection, transaction, eventKey, applicationId, taskId, itemId, "consume",
            consumed, stock.Available, stock.Available, stock.Frozen, afterFrozen, stock.Discrepancy, stock.Discrepancy,
            actor, cancellationToken);
        return new InventoryChange(stock.Available, stock.Available, stock.Frozen, afterFrozen, stock.Discrepancy, stock.Discrepancy);
    }

    public async Task<InventoryChange?> ApplyRecoveryAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        LocationDto location,
        string itemId,
        int movedQuantity,
        int recoveredQuantity,
        int missingQuantity,
        string? applicationId,
        string? taskId,
        string eventKey,
        string actor,
        CancellationToken cancellationToken = default)
    {
        itemId = Normalization.ItemId(itemId);
        location = Normalization.Location(location);
        var stock = await GetAsync(connection, transaction, location, itemId, cancellationToken);
        if (stock is null) return null;

        var consumedFrozen = Math.Min(movedQuantity, stock.Frozen);
        var afterAvailable = stock.Available + recoveredQuantity;
        var afterFrozen = stock.Frozen - consumedFrozen;
        var afterDiscrepancy = stock.Discrepancy + missingQuantity;
        await UpdateStockAsync(connection, transaction, stock, afterAvailable, afterFrozen, afterDiscrepancy, cancellationToken);
        await InsertTransactionAsync(connection, transaction, eventKey, applicationId, taskId, itemId, "recovery",
            movedQuantity, stock.Available, afterAvailable, stock.Frozen, afterFrozen, stock.Discrepancy, afterDiscrepancy,
            actor, cancellationToken);
        return new InventoryChange(stock.Available, afterAvailable, stock.Frozen, afterFrozen, stock.Discrepancy, afterDiscrepancy);
    }

    public async Task<InventoryChange?> AdjustDiscrepancyAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        LocationDto location,
        string itemId,
        int quantity,
        bool restore,
        string? applicationId,
        string? taskId,
        string eventKey,
        string actor,
        CancellationToken cancellationToken = default)
    {
        itemId = Normalization.ItemId(itemId);
        location = Normalization.Location(location);
        var stock = await GetAsync(connection, transaction, location, itemId, cancellationToken);
        if (stock is null) return null;
        var adjust = Math.Min(quantity, stock.Discrepancy);
        if (adjust <= 0) return null;

        var afterAvailable = restore ? stock.Available + adjust : stock.Available;
        var afterDiscrepancy = stock.Discrepancy - adjust;
        await UpdateStockAsync(connection, transaction, stock, afterAvailable, stock.Frozen, afterDiscrepancy, cancellationToken);
        await InsertTransactionAsync(connection, transaction, eventKey, applicationId, taskId, itemId,
            restore ? "discrepancy_restore" : "discrepancy_write_off",
            adjust, stock.Available, afterAvailable, stock.Frozen, stock.Frozen, stock.Discrepancy, afterDiscrepancy,
            actor, cancellationToken);
        return new InventoryChange(stock.Available, afterAvailable, stock.Frozen, stock.Frozen, stock.Discrepancy, afterDiscrepancy);
    }

    public static async Task UpdateStockAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        StockSnapshot before,
        int available,
        int frozen,
        int discrepancy,
        CancellationToken cancellationToken = default)
    {
        var rowsAffected = await DbUtil.ExecuteAsync(connection,
            """
            UPDATE inventory_stock
            SET available_qty=$available, frozen_qty=$frozen, discrepancy_qty=$discrepancy,
                version=version+1, updated_at=$now
            WHERE server_id=$server AND dimension=$dimension AND x=$x AND y=$y AND z=$z
              AND container_type=$container AND item_id=$item AND version=$version
            """,
            transaction,
            ("$available", Math.Max(0, available)), ("$frozen", Math.Max(0, frozen)),
            ("$discrepancy", Math.Max(0, discrepancy)), ("$now", Clock.Now),
            ("$server", before.ServerId), ("$dimension", before.Dimension), ("$x", before.X),
            ("$y", before.Y), ("$z", before.Z), ("$container", before.ContainerType),
            ("$item", before.ItemId), ("$version", before.Version));

        if (rowsAffected != 1)
        {
            throw new ApiException(409, "stock_conflict", "库存记录已变更或不存在，请重试。");
        }
    }

    public static async Task InsertTransactionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string eventKey,
        string? applicationId,
        string? taskId,
        string itemId,
        string kind,
        int quantity,
        int beforeAvailable,
        int afterAvailable,
        int beforeFrozen,
        int afterFrozen,
        int beforeDiscrepancy,
        int afterDiscrepancy,
        string actor,
        CancellationToken cancellationToken = default)
    {
        await DbUtil.ExecuteAsync(connection,
            """
            INSERT INTO inventory_transactions(
                event_key, application_id, task_id, item_id, kind, quantity,
                before_available, after_available, before_frozen, after_frozen,
                before_discrepancy, after_discrepancy, actor, created_at)
            VALUES($eventKey,$applicationId,$taskId,$itemId,$kind,$quantity,
                $beforeAvailable,$afterAvailable,$beforeFrozen,$afterFrozen,
                $beforeDiscrepancy,$afterDiscrepancy,$actor,$now)
            """,
            transaction,
            ("$eventKey", eventKey), ("$applicationId", applicationId), ("$taskId", taskId),
            ("$itemId", itemId), ("$kind", kind), ("$quantity", quantity),
            ("$beforeAvailable", beforeAvailable), ("$afterAvailable", afterAvailable),
            ("$beforeFrozen", beforeFrozen), ("$afterFrozen", afterFrozen),
            ("$beforeDiscrepancy", beforeDiscrepancy), ("$afterDiscrepancy", afterDiscrepancy),
            ("$actor", actor), ("$now", Clock.Now));
    }
}
