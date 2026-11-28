using System.Text.Json;
using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;

namespace Logistics.Api.Data;

public static class SchemaInitializer
{
    private static readonly PasswordHasher<string> PasswordHasher = new();

    public static async Task InitializeAsync(
        Db db,
        string schemaPath,
        string? itemsSamplePath,
        ServerKeyStore keyStore,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        var schemaSql = await File.ReadAllTextAsync(schemaPath, cancellationToken);
        await using var connection = await db.OpenAsync(cancellationToken);

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = schemaSql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL;";
            await pragma.ExecuteNonQueryAsync(cancellationToken);
        }

        var now = Clock.Now;

        // Administrator account.
        var adminUsername = Environment.GetEnvironmentVariable("ADMIN_USERNAME")?.Trim();
        if (string.IsNullOrWhiteSpace(adminUsername)) adminUsername = "admin";
        var adminPassword = Environment.GetEnvironmentVariable("ADMIN_PASSWORD");
        if (string.IsNullOrWhiteSpace(adminPassword)) adminPassword = "Admin@123456";

        var existingAdmin = await DbUtil.ScalarAsync(connection,
            "SELECT id FROM admin_users WHERE username=$username", null, ("$username", adminUsername));
        if (existingAdmin is null)
        {
            var adminId = Ids.New("ADMIN");
            var passwordHash = PasswordHasher.HashPassword(adminUsername, adminPassword);
            await DbUtil.ExecuteAsync(connection,
                "INSERT INTO admin_users(id, username, password_hash, created_at) VALUES($id,$username,$hash,$now)",
                null,
                ("$id", adminId), ("$username", adminUsername), ("$hash", passwordHash), ("$now", now));
            logger.LogInformation("Seeded administrator {Username}", adminUsername);
        }

        // Demo game server.
        const string demoServerId = "demo-server";
        if (await DbUtil.ScalarAsync(connection, "SELECT id FROM game_servers WHERE id=$id", null, ("$id", demoServerId)) is null)
        {
            await DbUtil.ExecuteAsync(connection,
                "INSERT INTO game_servers(id, display_name, status, created_at) VALUES($id,$name,'offline',$now)",
                null, ("$id", demoServerId), ("$name", "演示服务器"), ("$now", now));
        }

        var gameServerKey = Environment.GetEnvironmentVariable("GAME_SERVER_KEY");
        if (string.IsNullOrWhiteSpace(gameServerKey)) gameServerKey = "demo-game-key-2026";
        keyStore.Set(demoServerId, gameServerKey);

        var hasActiveKey = await DbUtil.ScalarAsync(connection,
            "SELECT id FROM server_keys WHERE server_id=$server AND active=1 LIMIT 1", null,
            ("$server", demoServerId));
        if (hasActiveKey is null)
        {
            await DbUtil.ExecuteAsync(connection,
                "INSERT INTO server_keys(id, server_id, key_hash, key_prefix, active, created_at) VALUES($id,$server,$hash,$prefix,1,$now)",
                null,
                ("$id", Ids.New("KEY")),
                ("$server", demoServerId),
                ("$hash", Hashing.Sha256Hex(gameServerKey)),
                ("$prefix", gameServerKey.Length <= 8 ? gameServerKey : gameServerKey[..8]),
                ("$now", now));
        }

        // Bot token for the demo server.
        var botToken = Environment.GetEnvironmentVariable("BOT_TOKEN");
        if (string.IsNullOrWhiteSpace(botToken)) botToken = "demo-bot-token-2026";
        var tokenHash = Hashing.Sha256Hex(botToken);
        var existingBot = await DbUtil.ScalarAsync(connection,
            "SELECT id FROM bot_tokens WHERE token_hash=$hash", null, ("$hash", tokenHash));
        if (existingBot is null)
        {
            await DbUtil.ExecuteAsync(connection,
                "INSERT INTO bot_tokens(id, server_id, token_hash, name, active, created_at) VALUES($id,$server,$hash,'默认 Bot',1,$now)",
                null,
                ("$id", Ids.New("BOT")), ("$server", demoServerId), ("$hash", tokenHash), ("$now", now));
        }

        await SeedItemsAsync(connection, itemsSamplePath, logger, cancellationToken);
        await SeedDemoInventoryAsync(connection, logger, cancellationToken);
    }

    private static async Task SeedDemoInventoryAsync(SqliteConnection connection, ILogger logger, CancellationToken cancellationToken)
    {
        var seed = new (string ItemId, int Quantity, int Slot)[]
        {
            ("stone", 500, 0),
            ("oak_log", 200, 1),
            ("diamond", 32, 2),
            ("iron_ingot", 100, 3),
            ("bread", 64, 4)
        };
        var existing = Convert.ToInt32(await DbUtil.ScalarAsync(connection,
            """
            SELECT COUNT(1) FROM inventory_stock
            WHERE server_id='demo-server' AND dimension='minecraft:overworld' AND x=100 AND y=64 AND z=100
              AND container_type='chest'
            """));
        if (existing > 0) return;

        var now = Clock.Now;
        await using var transaction = connection.BeginTransaction();
        foreach (var entry in seed)
        {
            await DbUtil.ExecuteAsync(connection,
                """
                INSERT INTO inventory_stock(server_id, dimension, x, y, z, container_type, item_id,
                    reported_qty, available_qty, frozen_qty, discrepancy_qty, version, updated_at)
                VALUES('demo-server','minecraft:overworld',100,64,100,'chest',$item,$qty,$qty,0,0,1,$now)
                ON CONFLICT(server_id, dimension, x, y, z, container_type, item_id) DO NOTHING
                """,
                transaction, ("$item", entry.ItemId), ("$qty", entry.Quantity), ("$now", now));
            await DbUtil.ExecuteAsync(connection,
                """
                INSERT INTO storage_slots(server_id, dimension, x, y, z, container_type, slot, item_id, quantity, scan_id, updated_at)
                VALUES('demo-server','minecraft:overworld',100,64,100,'chest',$slot,$item,$qty,'demo-seed',$now)
                ON CONFLICT(server_id, dimension, x, y, z, container_type, slot, item_id) DO NOTHING
                """,
                transaction, ("$slot", entry.Slot), ("$item", entry.ItemId), ("$qty", entry.Quantity), ("$now", now));
        }
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("Seeded demo inventory at demo-server minecraft:overworld 100,64,100");
    }

    private static async Task SeedItemsAsync(
        SqliteConnection connection,
        string? itemsSamplePath,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var seeds = new List<ItemSeed>();
        var sourceRevision = "builtin-2026-02";

        if (!string.IsNullOrWhiteSpace(itemsSamplePath) && File.Exists(itemsSamplePath))
        {
            try
            {
                var json = await File.ReadAllTextAsync(itemsSamplePath, cancellationToken);
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                JsonElement array = root;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("sourceRevision", out var revision) && revision.ValueKind == JsonValueKind.String)
                        sourceRevision = revision.GetString() ?? sourceRevision;
                    if (root.TryGetProperty("items", out var itemsElement)) array = itemsElement;
                    else if (root.TryGetProperty("Items", out var itemsElement2)) array = itemsElement2;
                }

                if (array.ValueKind == JsonValueKind.Array)
                {
                    foreach (var element in array.EnumerateArray())
                    {
                        var id = GetString(element, "id") ?? GetString(element, "itemKey");
                        var namespaceId = GetString(element, "namespaceId") ?? GetString(element, "namespace_id");
                        if (string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(namespaceId))
                            id = namespaceId.Contains(':') ? namespaceId[(namespaceId.IndexOf(':') + 1)..] : namespaceId;
                        if (string.IsNullOrWhiteSpace(id)) continue;
                        if (string.IsNullOrWhiteSpace(namespaceId)) namespaceId = "minecraft:" + id;
                        var displayName = GetString(element, "displayName") ?? GetString(element, "display_name") ?? id;
                        var category = GetString(element, "category") ?? "misc";
                        var obtainable = GetBool(element, "obtainable") ?? true;
                        var filterReason = GetString(element, "filterReason") ?? GetString(element, "filter_reason");
                        seeds.Add(new ItemSeed(Normalization.ItemId(id), namespaceId!, displayName, category, obtainable, filterReason));
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "导入 items.sample.json 失败，将使用内置物品目录");
                seeds.Clear();
            }
        }

        if (seeds.Count == 0) seeds = BuiltinItems();
        if (seeds.Count == 0) return;

        var now = Clock.Now;
        await using var transaction = connection.BeginTransaction();
        foreach (var item in seeds)
        {
            await DbUtil.ExecuteAsync(connection,
                """
                INSERT INTO items(item_key, namespace_id, display_name, category, base_obtainable, filter_reason, source_page, source_revision, updated_at)
                VALUES($id,$namespace,$display,$category,$obtainable,$reason,'builtin://demo',$revision,$now)
                ON CONFLICT(item_key) DO UPDATE SET
                    namespace_id=excluded.namespace_id,
                    display_name=excluded.display_name,
                    category=excluded.category,
                    base_obtainable=excluded.base_obtainable,
                    filter_reason=COALESCE(excluded.filter_reason, items.filter_reason),
                    source_revision=excluded.source_revision,
                    updated_at=excluded.updated_at
                """,
                transaction,
                ("$id", item.Id),
                ("$namespace", item.NamespaceId),
                ("$display", item.DisplayName),
                ("$category", item.Category),
                ("$obtainable", item.Obtainable ? 1 : 0),
                ("$reason", item.FilterReason),
                ("$revision", sourceRevision),
                ("$now", now));
        }
        await transaction.CommitAsync(cancellationToken);

        await DbUtil.ExecuteAsync(connection,
            "INSERT INTO app_settings(key,value) VALUES('items_source_revision',$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value",
            null, ("$value", sourceRevision));
        logger.LogInformation("Item catalog ready with {Count} items", seeds.Count);
    }

    private static string? GetString(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        }
        return null;
    }

    private static bool? GetBool(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) return property.Value.GetBoolean();
            if (property.Value.ValueKind == JsonValueKind.Number) return property.Value.GetInt32() != 0;
        }
        return null;
    }

    private sealed record ItemSeed(string Id, string NamespaceId, string DisplayName, string Category, bool Obtainable, string? FilterReason);

    private static List<ItemSeed> BuiltinItems() =>
    [
        new("stone", "minecraft:stone", "石头", "building", true, null),
        new("cobblestone", "minecraft:cobblestone", "圆石", "building", true, null),
        new("stone_bricks", "minecraft:stone_bricks", "石砖", "building", true, null),
        new("oak_log", "minecraft:oak_log", "橡木原木", "natural", true, null),
        new("oak_planks", "minecraft:oak_planks", "橡木木板", "building", true, null),
        new("oak_sapling", "minecraft:oak_sapling", "橡树树苗", "natural", true, null),
        new("dirt", "minecraft:dirt", "泥土", "natural", true, null),
        new("grass_block", "minecraft:grass_block", "草方块", "natural", true, null),
        new("sand", "minecraft:sand", "沙子", "natural", true, null),
        new("sandstone", "minecraft:sandstone", "砂岩", "building", true, null),
        new("gravel", "minecraft:gravel", "砂砾", "natural", true, null),
        new("clay", "minecraft:clay", "黏土", "natural", true, null),
        new("glass", "minecraft:glass", "玻璃", "building", true, null),
        new("coal", "minecraft:coal", "煤炭", "ore", true, null),
        new("charcoal", "minecraft:charcoal", "木炭", "material", true, null),
        new("raw_iron", "minecraft:raw_iron", "粗铁", "ore", true, null),
        new("iron_ingot", "minecraft:iron_ingot", "铁锭", "material", true, null),
        new("iron_block", "minecraft:iron_block", "铁块", "building", true, null),
        new("raw_copper", "minecraft:raw_copper", "粗铜", "ore", true, null),
        new("copper_ingot", "minecraft:copper_ingot", "铜锭", "material", true, null),
        new("raw_gold", "minecraft:raw_gold", "粗金", "ore", true, null),
        new("gold_ingot", "minecraft:gold_ingot", "金锭", "material", true, null),
        new("gold_block", "minecraft:gold_block", "金块", "building", true, null),
        new("diamond", "minecraft:diamond", "钻石", "ore", true, null),
        new("diamond_block", "minecraft:diamond_block", "钻石块", "building", true, null),
        new("emerald", "minecraft:emerald", "绿宝石", "ore", true, null),
        new("lapis_lazuli", "minecraft:lapis_lazuli", "青金石", "material", true, null),
        new("redstone", "minecraft:redstone", "红石", "redstone", true, null),
        new("quartz", "minecraft:quartz", "下界石英", "material", true, null),
        new("netherite_scrap", "minecraft:netherite_scrap", "下界合金碎片", "material", true, null),
        new("netherite_ingot", "minecraft:netherite_ingot", "下界合金锭", "material", true, null),
        new("stick", "minecraft:stick", "木棍", "material", true, null),
        new("torch", "minecraft:torch", "火把", "decoration", true, null),
        new("crafting_table", "minecraft:crafting_table", "工作台", "decoration", true, null),
        new("furnace", "minecraft:furnace", "熔炉", "decoration", true, null),
        new("chest", "minecraft:chest", "箱子", "decoration", true, null),
        new("hopper", "minecraft:hopper", "漏斗", "redstone", true, null),
        new("bucket", "minecraft:bucket", "桶", "tool", true, null),
        new("water_bucket", "minecraft:water_bucket", "水桶", "tool", true, null),
        new("lava_bucket", "minecraft:lava_bucket", "岩浆桶", "tool", true, null),
        new("ender_pearl", "minecraft:ender_pearl", "末影珍珠", "end", true, null),
        new("blaze_rod", "minecraft:blaze_rod", "烈焰棒", "nether", true, null),
        new("obsidian", "minecraft:obsidian", "黑曜石", "building", true, null),
        new("netherrack", "minecraft:netherrack", "下界岩", "natural", true, null),
        new("soul_sand", "minecraft:soul_sand", "灵魂沙", "natural", true, null),
        new("glowstone", "minecraft:glowstone", "荧石", "decoration", true, null),
        new("end_portal_frame", "minecraft:end_portal_frame", "末地传送门框架", "end", true, null),
        new("wheat", "minecraft:wheat", "小麦", "food", true, null),
        new("bread", "minecraft:bread", "面包", "food", true, null),
        new("apple", "minecraft:apple", "苹果", "food", true, null),
        new("bone", "minecraft:bone", "骨头", "material", true, null),
        new("string", "minecraft:string", "线", "material", true, null),
        new("feather", "minecraft:feather", "羽毛", "material", true, null),
        new("leather", "minecraft:leather", "皮革", "material", true, null),
        new("gunpowder", "minecraft:gunpowder", "火药", "material", true, null),
        new("barrier", "minecraft:barrier", "屏障", "misc", false, "创造模式专属物品")
    ];
}
