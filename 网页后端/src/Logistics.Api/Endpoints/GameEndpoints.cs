using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;
using Microsoft.Data.Sqlite;

namespace Logistics.Api.Endpoints;

public static class GameEndpoints
{
    public static void MapGameEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/game");

        group.MapPost("/heartbeat", async (GameHeartbeatRequest request, HttpContext http, Db db) =>
        {
            var serverId = RequireServerId(http);
            if (!string.Equals(request.ServerId, serverId, StringComparison.OrdinalIgnoreCase))
                throw new ApiException(403, "forbidden", "body.serverId 与签名服务器不一致。");
            await using var connection = await db.OpenAsync(http.RequestAborted);
            await DbUtil.ExecuteAsync(connection,
                "UPDATE game_servers SET status='online', last_seen_at=$now WHERE id=$id",
                null, ("$now", Clock.Now), ("$id", serverId));
            if (!string.IsNullOrWhiteSpace(request.Version))
            {
                await DbUtil.ExecuteAsync(connection,
                    "INSERT INTO app_settings(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                    null, ("$key", $"server_version:{serverId}"), ("$value", request.Version));
            }
            return Results.Ok(new { ok = true, serverId, status = "online", serverTime = Clock.Now });
        });

        group.MapPost("/storage/upload", async (
            GameStorageUploadRequest request, HttpContext http, Db db, InventoryService inventory) =>
        {
            var serverId = RequireServerId(http);
            if (!string.Equals(request.ServerId, serverId, StringComparison.OrdinalIgnoreCase))
                throw new ApiException(403, "forbidden", "body.serverId 与签名服务器不一致。");
            if (string.IsNullOrWhiteSpace(request.ScanId))
                throw new ApiException(400, "validation_error", "scanId 不能为空。");
            if (request.ChunkCount <= 0 || request.ChunkIndex < 0 || request.ChunkIndex >= request.ChunkCount)
                throw new ApiException(400, "validation_error", "chunkIndex/chunkCount 不合法。");
            if (string.IsNullOrWhiteSpace(request.Dimension))
                throw new ApiException(400, "validation_error", "dimension 不能为空。");

            var acceptedContainers = 0;
            var acceptedSlots = 0;
            await using var connection = await db.OpenAsync(http.RequestAborted);
            await using var transaction = connection.BeginTransaction(deferred: false);
            var affected = new HashSet<(int X, int Y, int Z, string Container, string Item)>();

            foreach (var container in request.Containers ?? Array.Empty<StorageContainerDto>())
            {
                if (string.IsNullOrWhiteSpace(container.ContainerType))
                    throw new ApiException(400, "validation_error", "containerType 不能为空。");
                var containerType = Normalization.ContainerType(container.ContainerType);
                acceptedContainers++;

                if (request.ReplaceContainer)
                {
                    await using (var existing = DbUtil.Command(connection,
                        """
                        SELECT DISTINCT item_id FROM storage_slots
                        WHERE server_id=$server AND dimension=$dimension AND x=$x AND y=$y AND z=$z AND container_type=$container
                        """, transaction,
                        ("$server", serverId), ("$dimension", request.Dimension), ("$x", container.X),
                        ("$y", container.Y), ("$z", container.Z), ("$container", containerType)))
                    await using (var reader = await existing.ExecuteReaderAsync(http.RequestAborted))
                    {
                        while (await reader.ReadAsync(http.RequestAborted))
                            affected.Add((container.X, container.Y, container.Z, containerType,
                                Normalization.ItemId(reader.GetString(0))));
                    }

                    await DbUtil.ExecuteAsync(connection,
                        """
                        DELETE FROM storage_slots
                        WHERE server_id=$server AND dimension=$dimension AND x=$x AND y=$y AND z=$z AND container_type=$container
                        """,
                        transaction,
                        ("$server", serverId), ("$dimension", request.Dimension), ("$x", container.X),
                        ("$y", container.Y), ("$z", container.Z), ("$container", containerType));
                }

                foreach (var slot in container.Slots ?? Array.Empty<StorageSlotDto>())
                {
                    if (string.IsNullOrWhiteSpace(slot.ItemId) || slot.Count < 0)
                        throw new ApiException(400, "validation_error", "槽位 itemId/count 不合法。");
                    var itemId = Normalization.ItemId(slot.ItemId);
                    acceptedSlots++;
                    affected.Add((container.X, container.Y, container.Z, containerType, itemId));
                    await DbUtil.ExecuteAsync(connection,
                        """
                        INSERT INTO storage_slots(server_id, dimension, x, y, z, container_type, slot, item_id, quantity, scan_id, updated_at)
                        VALUES($server,$dimension,$x,$y,$z,$container,$slot,$item,$qty,$scan,$now)
                        ON CONFLICT(server_id, dimension, x, y, z, container_type, slot, item_id)
                        DO UPDATE SET quantity=excluded.quantity, scan_id=excluded.scan_id, updated_at=excluded.updated_at
                        """,
                        transaction,
                        ("$server", serverId), ("$dimension", request.Dimension), ("$x", container.X),
                        ("$y", container.Y), ("$z", container.Z), ("$container", containerType),
                        ("$slot", slot.Slot), ("$item", itemId), ("$qty", slot.Count),
                        ("$scan", request.ScanId), ("$now", Clock.Now));
                }
            }

            foreach (var entry in affected)
            {
                var reportedObj = await DbUtil.ScalarAsync(connection,
                    """
                    SELECT COALESCE(SUM(quantity),0) FROM storage_slots
                    WHERE server_id=$server AND dimension=$dimension AND x=$x AND y=$y AND z=$z
                      AND container_type=$container AND item_id=$item
                    """,
                    transaction,
                    ("$server", serverId), ("$dimension", request.Dimension), ("$x", entry.X),
                    ("$y", entry.Y), ("$z", entry.Z), ("$container", entry.Container), ("$item", entry.Item));
                var reported = Convert.ToInt32(reportedObj);

                var location = new LocationDto(serverId, request.Dimension, entry.X, entry.Y, entry.Z, entry.Container);
                var existing = await inventory.GetAsync(connection, transaction, location, entry.Item, http.RequestAborted);
                var frozen = existing?.Frozen ?? 0;
                var discrepancy = existing?.Discrepancy ?? 0;
                var available = Math.Max(0, reported - frozen - discrepancy);

                if (existing is null)
                {
                    await DbUtil.ExecuteAsync(connection,
                        """
                        INSERT INTO inventory_stock(server_id, dimension, x, y, z, container_type, item_id,
                            reported_qty, available_qty, frozen_qty, discrepancy_qty, version, updated_at)
                        VALUES($server,$dimension,$x,$y,$z,$container,$item,$reported,$available,0,0,1,$now)
                        """,
                        transaction,
                        ("$server", serverId), ("$dimension", request.Dimension), ("$x", entry.X),
                        ("$y", entry.Y), ("$z", entry.Z), ("$container", entry.Container), ("$item", entry.Item),
                        ("$reported", reported), ("$available", available), ("$now", Clock.Now));
                }
                else
                {
                    await DbUtil.ExecuteAsync(connection,
                        """
                        UPDATE inventory_stock SET reported_qty=$reported, available_qty=$available,
                            version=version+1, updated_at=$now
                        WHERE server_id=$server AND dimension=$dimension AND x=$x AND y=$y AND z=$z
                          AND container_type=$container AND item_id=$item
                        """,
                        transaction,
                        ("$reported", reported), ("$available", available), ("$now", Clock.Now),
                        ("$server", serverId), ("$dimension", request.Dimension), ("$x", entry.X),
                        ("$y", entry.Y), ("$z", entry.Z), ("$container", entry.Container), ("$item", entry.Item));
                }

                if (reported < frozen + discrepancy)
                {
                    await ApplicationReader.WriteAlertAsync(connection, transaction, "warning", "reported_below_frozen",
                        $"扫描报告数量 {reported} 小于冻结+差异 {frozen + discrepancy}（{entry.Item}）。",
                        null, null, http.RequestAborted);
                }
            }

            await DbUtil.ExecuteAsync(connection,
                "UPDATE game_servers SET status='online', last_seen_at=$now WHERE id=$id",
                transaction, ("$now", Clock.Now), ("$id", serverId));
            await DbUtil.ExecuteAsync(connection,
                "INSERT INTO app_settings(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                transaction, ("$key", $"last_scan:{serverId}"), ("$value", request.ScanId));
            await transaction.CommitAsync(http.RequestAborted);

            return Results.Ok(new GameStorageUploadResponse(request.ScanId, acceptedContainers, acceptedSlots,
                request.ChunkIndex >= request.ChunkCount - 1));
        });

        // Fabric mod: live region scan, grouped by channel + block position.
        group.MapPost("/container-scan", async (
            ContainerScanUploadRequest request, HttpContext http, Db db, InventoryService inventory) =>
        {
            var serverId = RequireServerId(http);
            if (!string.Equals(request.ServerId, serverId, StringComparison.OrdinalIgnoreCase))
                throw new ApiException(403, "forbidden", "body.serverId 与签名服务器不一致。");
            if (string.IsNullOrWhiteSpace(request.ScanId))
                throw new ApiException(400, "validation_error", "scanId 不能为空。");
            if (string.IsNullOrWhiteSpace(request.Dimension))
                throw new ApiException(400, "validation_error", "dimension 不能为空。");
            if (request.Records is null || request.Records.Count == 0)
                throw new ApiException(400, "validation_error", "records 不能为空。");

            var groups = new Dictionary<(string ChannelId, string Dimension, int X, int Y, int Z),
                List<ContainerScanRecord>>();
            foreach (var record in request.Records)
            {
                if (record.ContainerPos is null)
                    throw new ApiException(400, "validation_error", "containerPos 不能为空。");
                if (record.Quantity < 0)
                    throw new ApiException(400, "validation_error", "quantity 不能为负数。");
                if (string.IsNullOrWhiteSpace(record.ItemId))
                    throw new ApiException(400, "validation_error", "itemId 不能为空。");
                var channelId = Normalization.ItemId(
                    string.IsNullOrWhiteSpace(record.ChannelId) ? request.ChannelId : record.ChannelId);
                if (string.IsNullOrWhiteSpace(channelId))
                    throw new ApiException(400, "validation_error", "channelId 不能为空。");
                var key = (channelId, request.Dimension,
                    record.ContainerPos.X, record.ContainerPos.Y, record.ContainerPos.Z);
                if (!groups.TryGetValue(key, out var list))
                {
                    list = new List<ContainerScanRecord>();
                    groups[key] = list;
                }
                list.Add(record);
            }

            var acceptedContainers = 0;
            var acceptedRecords = 0;
            var mixedContainers = 0;
            await using var connection = await db.OpenAsync(http.RequestAborted);
            await using var transaction = connection.BeginTransaction(deferred: false);

            foreach (var (key, groupRecords) in groups)
            {
                var distinctItems = groupRecords
                    .Select(x => Normalization.ItemId(x.ItemId))
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var hasDifferentItems = distinctItems.Count > 1 || groupRecords.Any(x => x.HasDifferentItems);
                var containerType = Normalization.ContainerType(
                    groupRecords.Select(x => x.ContainerType).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "barrel");
                var totalQuantity = groupRecords.Sum(x => x.Quantity);
                var itemKinds = distinctItems.Count;
                if (hasDifferentItems) mixedContainers++;
                acceptedContainers++;
                acceptedRecords += groupRecords.Count;

                await DbUtil.ExecuteAsync(connection,
                    "DELETE FROM channel_container_items WHERE server_id=$server AND channel_id=$channel AND dimension=$dimension AND x=$x AND y=$y AND z=$z",
                    transaction,
                    ("$server", serverId), ("$channel", key.ChannelId), ("$dimension", key.Dimension),
                    ("$x", key.X), ("$y", key.Y), ("$z", key.Z));
                foreach (var record in groupRecords)
                {
                    var itemId = Normalization.ItemId(record.ItemId);
                    await DbUtil.ExecuteAsync(connection,
                        """
                        INSERT INTO channel_container_items(server_id, channel_id, dimension, x, y, z, item_id, quantity,
                            has_different_items, last_scan_id, updated_at)
                        VALUES($server,$channel,$dimension,$x,$y,$z,$item,$qty,$mixed,$scan,$now)
                        ON CONFLICT(server_id, channel_id, dimension, x, y, z, item_id)
                        DO UPDATE SET quantity=excluded.quantity, has_different_items=excluded.has_different_items,
                            last_scan_id=excluded.last_scan_id, updated_at=excluded.updated_at
                        """,
                        transaction,
                        ("$server", serverId), ("$channel", key.ChannelId), ("$dimension", key.Dimension),
                        ("$x", key.X), ("$y", key.Y), ("$z", key.Z), ("$item", itemId), ("$qty", record.Quantity),
                        ("$mixed", hasDifferentItems ? 1 : 0), ("$scan", request.ScanId), ("$now", Clock.Now));
                }
                await DbUtil.ExecuteAsync(connection,
                    """
                    INSERT INTO channel_containers(server_id, channel_id, dimension, x, y, z, container_type,
                        item_kinds, total_quantity, has_different_items, last_scan_id, updated_at)
                    VALUES($server,$channel,$dimension,$x,$y,$z,$container,$kinds,$total,$mixed,$scan,$now)
                    ON CONFLICT(server_id, channel_id, dimension, x, y, z)
                    DO UPDATE SET container_type=excluded.container_type, item_kinds=excluded.item_kinds,
                        total_quantity=excluded.total_quantity, has_different_items=excluded.has_different_items,
                        last_scan_id=excluded.last_scan_id, updated_at=excluded.updated_at
                    """,
                    transaction,
                    ("$server", serverId), ("$channel", key.ChannelId), ("$dimension", key.Dimension),
                    ("$x", key.X), ("$y", key.Y), ("$z", key.Z), ("$container", containerType),
                    ("$kinds", itemKinds), ("$total", totalQuantity), ("$mixed", hasDifferentItems ? 1 : 0),
                    ("$scan", request.ScanId), ("$now", Clock.Now));

                // 让扫描到的容器同时成为可下发的库存：按容器内每个物品汇总上报数量，
                // 与 /api/game/storage/upload 的规则保持一致（available = reported - frozen - discrepancy）。
                foreach (var itemGroup in groupRecords.GroupBy(x => Normalization.ItemId(x.ItemId)))
                {
                    var itemId = itemGroup.Key;
                    if (string.IsNullOrWhiteSpace(itemId)) continue;
                    var reported = itemGroup.Sum(x => x.Quantity);
                    var stockLocation = new LocationDto(serverId, request.Dimension, key.X, key.Y, key.Z, containerType);
                    var existing = await inventory.GetAsync(connection, transaction, stockLocation, itemId, http.RequestAborted);
                    var frozenQty = existing?.Frozen ?? 0;
                    var discrepancyQty = existing?.Discrepancy ?? 0;
                    var availableQty = Math.Max(0, reported - frozenQty - discrepancyQty);
                    if (existing is null)
                    {
                        await DbUtil.ExecuteAsync(connection,
                            """
                            INSERT INTO inventory_stock(server_id, dimension, x, y, z, container_type, item_id,
                                reported_qty, available_qty, frozen_qty, discrepancy_qty, version, updated_at)
                            VALUES($server,$dimension,$x,$y,$z,$container,$item,$reported,$available,0,0,1,$now)
                            """,
                            transaction,
                            ("$server", serverId), ("$dimension", request.Dimension), ("$x", key.X),
                            ("$y", key.Y), ("$z", key.Z), ("$container", containerType), ("$item", itemId),
                            ("$reported", reported), ("$available", availableQty), ("$now", Clock.Now));
                    }
                    else
                    {
                        await DbUtil.ExecuteAsync(connection,
                            """
                            UPDATE inventory_stock SET reported_qty=$reported, available_qty=$available,
                                version=version+1, updated_at=$now
                            WHERE server_id=$server AND dimension=$dimension AND x=$x AND y=$y AND z=$z
                              AND container_type=$container AND item_id=$item
                            """,
                            transaction,
                            ("$reported", reported), ("$available", availableQty), ("$now", Clock.Now),
                            ("$server", serverId), ("$dimension", request.Dimension), ("$x", key.X),
                            ("$y", key.Y), ("$z", key.Z), ("$container", containerType), ("$item", itemId));
                    }
                    if (reported < frozenQty + discrepancyQty)
                    {
                        await ApplicationReader.WriteAlertAsync(connection, transaction, "warning", "reported_below_frozen",
                            $"扫描报告数量 {reported} 小于冻结+差异 {frozenQty + discrepancyQty}（{itemId} 在 {key.X},{key.Y},{key.Z}）。",
                            null, null, http.RequestAborted);
                    }
                }
                if (hasDifferentItems)
                {
                    var itemSummary = string.Join("、", groupRecords.GroupBy(x => Normalization.ItemId(x.ItemId))
                        .Select(g => g.Key + "×" + g.Sum(x => x.Quantity)));
                    var message = $"通道 {key.ChannelId} 的容器 ({key.X},{key.Y},{key.Z}) 检测到不同物品：{itemSummary}，请检查该容器。";
                    var existingAlert = await DbUtil.ScalarAsync(connection,
                        "SELECT id FROM alerts WHERE code='container_mixed_items' AND acknowledged=0 AND message=$message LIMIT 1",
                        transaction, ("$message", message));
                    if (existingAlert is null)
                    {
                        await ApplicationReader.WriteAlertAsync(connection, transaction, "error", "container_mixed_items",
                            message, null, null, http.RequestAborted);
                    }
                }
            }

            await DbUtil.ExecuteAsync(connection,
                """
                INSERT INTO channel_scan_runs(server_id, scan_id, channel_id, dimension, container_count, record_count,
                    mixed_container_count, captured_at, created_at)
                VALUES($server,$scan,$channel,$dimension,$containers,$records,$mixed,$captured,$now)
                ON CONFLICT(server_id, scan_id, channel_id) DO UPDATE SET
                    container_count=excluded.container_count, record_count=excluded.record_count,
                    mixed_container_count=excluded.mixed_container_count, captured_at=excluded.captured_at
                """,
                transaction,
                ("$server", serverId), ("$scan", request.ScanId), ("$channel", Normalization.ItemId(request.ChannelId)),
                ("$dimension", request.Dimension), ("$containers", acceptedContainers), ("$records", acceptedRecords),
                ("$mixed", mixedContainers), ("$captured", (object?)request.CapturedAt ?? DBNull.Value),
                ("$now", Clock.Now));
            await DbUtil.ExecuteAsync(connection,
                "UPDATE game_servers SET status='online', last_seen_at=$now WHERE id=$id",
                transaction, ("$now", Clock.Now), ("$id", serverId));
            await transaction.CommitAsync(http.RequestAborted);

            return Results.Ok(new ContainerScanUploadResponse(request.ScanId, Normalization.ItemId(request.ChannelId),
                acceptedContainers, acceptedRecords, mixedContainers));
        });

        group.MapGet("/commands/next", async (HttpContext http, Db db) =>
        {
            var serverId = RequireServerId(http);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            await using var transaction = connection.BeginTransaction(deferred: false);

            string? id = null;
            string? type = null;
            string? payload = null;
            string? createdAt = null;
            await using (var command = DbUtil.Command(connection,
                """
                SELECT id, type, payload_json, created_at FROM game_server_commands
                WHERE server_id=$server AND status='pending'
                ORDER BY created_at ASC LIMIT 1
                """, transaction, ("$server", serverId)))
            await using (var reader = await command.ExecuteReaderAsync(http.RequestAborted))
            {
                if (await reader.ReadAsync(http.RequestAborted))
                {
                    id = reader.GetString(0);
                    type = reader.GetString(1);
                    payload = reader.GetNullableString(2);
                    createdAt = reader.GetString(3);
                }
            }

            if (id is null)
            {
                await transaction.CommitAsync(http.RequestAborted);
                return Results.NoContent();
            }

            await DbUtil.ExecuteAsync(connection,
                "UPDATE game_server_commands SET status='claimed', claimed_at=$now WHERE id=$id",
                transaction, ("$now", Clock.Now), ("$id", id));
            await transaction.CommitAsync(http.RequestAborted);
            return Results.Ok(new GameCommandDto(id, type!, payload, createdAt!));
        });

        group.MapPost("/commands/{id}/progress", async (
            string id, GameCommandProgressRequest request, HttpContext http, Db db) =>
        {
            var serverId = RequireServerId(http);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            var affected = await DbUtil.ExecuteAsync(connection,
                """
                UPDATE game_server_commands SET progress_json=$progress,
                    status=CASE WHEN status='pending' THEN 'claimed' ELSE status END,
                    claimed_at=COALESCE(claimed_at,$now)
                WHERE id=$id AND server_id=$server
                """,
                null,
                ("$progress", AppJson.Serialize(request)),
                ("$now", Clock.Now),
                ("$id", id), ("$server", serverId));
            if (affected == 0) throw new ApiException(404, "command_not_found", "命令不存在。");
            return Results.Ok(new { ok = true });
        });

        group.MapPost("/commands/{id}/complete", async (
            string id, GameCommandCompleteRequest request, HttpContext http, Db db) =>
        {
            var serverId = RequireServerId(http);
            await using var connection = await db.OpenAsync(http.RequestAborted);
            var affected = await DbUtil.ExecuteAsync(connection,
                """
                UPDATE game_server_commands SET status=$status, result_json=$result,
                    completed_at=$now, progress_json=COALESCE(progress_json,'{"percent":100}')
                WHERE id=$id AND server_id=$server
                """,
                null,
                ("$status", request.Success ? "completed" : "failed"),
                ("$result", request.ResultJson),
                ("$now", Clock.Now), ("$id", id), ("$server", serverId));
            if (affected == 0) throw new ApiException(404, "command_not_found", "命令不存在。");
            return Results.Ok(new { ok = true, success = request.Success });
        });
    }

    private static string RequireServerId(HttpContext http)
    {
        var serverId = http.Items["GameServerId"] as string;
        if (string.IsNullOrWhiteSpace(serverId))
            throw new ApiException(401, "unauthorized", "缺少游戏服务器签名。");
        return serverId;
    }
}
