using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

// Item catalog builder for Java Edition item IDs.
// Primary source: https://zh.minecraft.wiki/w/Java版数据值/物品ID
// The primary page links to Java版数据值/方块ID for block-item IDs; both are merged.
// The result is filtered by item-rules.json and written as UTF-8 JSON.

var root = FindRoot();
var output = Path.Combine(root, "网页后端", "data", "items.sample.json");
var rulesPath = Path.Combine(root, "网页后端", "data", "item-rules.json");
var cacheDir = Path.Combine(root, "网页后端", "tools", "ItemCatalogBuilder", "cache");
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--output" && i + 1 < args.Length) output = args[++i];
    else if (args[i] == "--rules" && i + 1 < args.Length) rulesPath = args[++i];
    else if (args[i] == "--cache" && i + 1 < args.Length) cacheDir = args[++i];
}
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
Directory.CreateDirectory(cacheDir);

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; LogisticsItemCatalog/1.0)");
const string itemUrl = "https://zh.minecraft.wiki/w/Java%E7%89%88%E6%95%B0%E6%8D%AE%E5%80%BC/%E7%89%A9%E5%93%81ID";
const string blockUrl = "https://zh.minecraft.wiki/w/Java%E7%89%88%E6%95%B0%E6%8D%AE%E5%80%BC/%E6%96%B9%E5%9D%97ID";
var itemHtml = await GetCached(itemUrl, "items.html");
var blockHtml = await GetCached(blockUrl, "blocks.html");

var items = new Dictionary<string, RawItem>(StringComparer.Ordinal);
var itemTable = LargestWikiTable(itemHtml);
foreach (Match row in Regex.Matches(itemTable, @"<tr[^>]*>(?<body>[\s\S]*?)</tr>", RegexOptions.IgnoreCase))
{
    var body = row.Groups["body"].Value;
    var name = Regex.Match(body, @"<span class=""sprite-text"">(?<v>[^<]+)</span>").Groups["v"].Value;
    var code = Regex.Match(body, @"<code>(?<v>[a-z0-9_]+)</code>").Groups["v"].Value;
    if (string.IsNullOrWhiteSpace(code)) continue;
    items.TryAdd(code, new RawItem(code, Clean(name), "item"));
}

var tables = WikiTables(blockHtml).ToList();
if (tables.Count < 2) throw new InvalidOperationException("block table not found");
foreach (Match row in Regex.Matches(tables[1], @"<tr[^>]*>(?<body>[\s\S]*?)</tr>", RegexOptions.IgnoreCase))
{
    var cells = Regex.Matches(row.Groups["body"].Value, @"<td(?<attrs>[^>]*)>(?<body>[\s\S]*?)</td>", RegexOptions.IgnoreCase);
    if (cells.Count < 4) continue;
    var name = Clean(TextOf(cells[1].Groups["body"].Value));
    var code = Clean(TextOf(cells[2].Groups["body"].Value));
    var form = Clean(TextOf(cells[3].Groups["body"].Value));
    var style = cells[3].Groups["attrs"].Value;
    if (!Regex.IsMatch(code, "^[a-z0-9_]+$")) continue;
    if (form == "ID相同" || style.Contains("80ff80", StringComparison.OrdinalIgnoreCase))
        items.TryAdd(code, new RawItem(code, name, "block"));
}

var rules = LoadRules(rulesPath);
var result = new List<CatalogItem>();
foreach (var item in items.Values)
{
    var (obtainable, reason) = ApplyRules(item.Id, rules);
    result.Add(new CatalogItem(
        item.Id,
        "minecraft:" + item.Id,
        item.Name,
        Category(item.Id),
        obtainable,
        reason,
        item.Source));
}
result.Sort((a, b) =>
{
    var c = string.Compare(a.Category, b.Category, StringComparison.Ordinal);
    return c != 0 ? c : string.Compare(a.Id, b.Id, StringComparison.Ordinal);
});

var json = JsonSerializer.Serialize(result, new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    WriteIndented = true,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
});
await File.WriteAllTextAsync(output, json, new UTF8Encoding(false));
Console.WriteLine($"Wrote {result.Count} items ({result.Count(x => x.Obtainable)} obtainable, {result.Count(x => !x.Obtainable)} filtered) -> {output}");
foreach (var group in result.GroupBy(x => x.Category).OrderByDescending(g => g.Count()))
    Console.WriteLine($"  {group.Key,-10} {group.Count(),5}");

async Task<string> GetCached(string url, string filename)
{
    var path = Path.Combine(cacheDir, filename);
    if (File.Exists(path)) return await File.ReadAllTextAsync(path);
    var text = await http.GetStringAsync(url);
    await File.WriteAllTextAsync(path, text, new UTF8Encoding(false));
    return text;
}

static string FindRoot()
{
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (dir is not null)
    {
        if (Directory.Exists(Path.Combine(dir.FullName, "网页后端")) && Directory.Exists(Path.Combine(dir.FullName, "网页前端")))
            return dir.FullName;
        dir = dir.Parent;
    }
    return Directory.GetCurrentDirectory();
}

static IEnumerable<string> WikiTables(string html)
{
    foreach (Match m in Regex.Matches(html, @"<table[^>]*class=""[^""]*wikitable[^""]*""[^>]*>[\s\S]*?</table>", RegexOptions.IgnoreCase))
        yield return m.Value;
}

static string LargestWikiTable(string html) => WikiTables(html).OrderByDescending(t => t.Length).First();

static string TextOf(string html) => Regex.Replace(html, "<[^>]+>", string.Empty);

static string Clean(string s) => WebUtility.HtmlDecode(Regex.Replace(s, @"\s+", " ")).Trim();

static RuleSet LoadRules(string path)
{
    using var doc = JsonDocument.Parse(File.ReadAllText(path));
    var r = doc.RootElement;
    static string[] Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Array
            ? p.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray()
            : [];
    return new RuleSet(
        Strings(r, "exactDeny").ToHashSet(StringComparer.Ordinal),
        Strings(r, "prefixDeny"),
        Strings(r, "suffixDeny"),
        Strings(r, "protectedAllow").ToHashSet(StringComparer.Ordinal));
}

static (bool, string?) ApplyRules(string id, RuleSet r)
{
    if (r.ProtectedAllow.Contains(id)) return (true, null);
    if (r.ExactDeny.Contains(id)) return (false, "默认不可在生存中获取 / 仅创造或命令获取");
    if (r.PrefixDeny.Any(id.StartsWith)) return (false, "仅结构、变种或命令获取");
    if (r.SuffixDeny.Any(id.EndsWith)) return (false, "刷怪蛋或仅方块变种，无独立可获取物品形式");
    return (true, null);
}

static string Category(string c)
{
    if (c.EndsWith("_spawn_egg")) return "生物相关";
    if (Has(c, "helmet", "chestplate", "leggings", "boots", "sword", "axe", "pickaxe", "shovel", "hoe", "bow", "crossbow", "arrow", "shield", "trident", "mace", "armor_stand")) return "战斗装备";
    if (Has(c, "shears", "flint_and_steel", "fishing_rod", "brush", "spyglass", "compass", "clock", "map", "lead", "name_tag", "saddle", "bundle", "bucket", "boat", "minecart", "rail")) return "工具与交通";
    if (Has(c, "redstone", "repeater", "comparator", "piston", "observer", "dispenser", "dropper", "hopper", "lever", "button", "pressure_plate", "daylight_detector", "target", "tripwire", "note_block", "jukebox", "lamp", "torch")) return "红石";
    if (Has(c, "_door", "_trapdoor", "_fence", "_stairs", "_slab", "_wall", "_brick", "_planks", "_log", "_wood", "_wool", "_terracotta", "_concrete", "_glass", "_carpet", "_sign", "_shelf", "scaffolding")) return "建筑方块";
    if (Has(c, "_ore", "_stone", "_dirt", "_sand", "_gravel", "_deepslate", "_tuff", "_basalt", "_andesite", "_diorite", "_granite", "_calcite", "_amethyst", "_leaves", "_sapling", "_flower", "_coral", "_vine", "_grass", "_moss", "_mushroom", "_fungus", "_roots", "_lily", "_cactus", "_bamboo", "_kelp", "_seagrass", "_ice", "_snow", "_magma", "_obsidian", "_netherrack", "_soul", "_sculk", "_dripstone", "_mud", "_clay", "_podzol", "_mycelium", "_pumpkin", "_melon", "_hay", "_wart", "_crimson", "_warped", "_chorus", "_sponge", "_egg")) return "自然方块";
    if (Has(c, "crafting_table", "furnace", "chest", "barrel", "smoker", "brewing_stand", "enchanting_table", "anvil", "grindstone", "smithing_table", "loom", "cartography_table", "fletching_table", "stonecutter", "composter", "cauldron", "beacon", "conduit", "bell", "campfire", "lantern", "bed", "bookshelf", "lectern", "respawn_anchor", "lodestone")) return "功能方块";
    if (Has(c, "banner", "candle", "flower_pot", "head", "skull", "painting", "item_frame", "sign", "carpet", "glass_pane", "bed")) return "装饰";
    if (Has(c, "apple", "bread", "cooked", "raw_", "beef", "porkchop", "chicken", "mutton", "rabbit", "cod", "salmon", "potato", "carrot", "beetroot", "melon_slice", "cookie", "cake", "pie", "stew", "soup", "honey", "milk", "chorus_fruit", "golden_apple", "sweet_berries", "glow_berries")) return "食物";
    if (Has(c, "ingot", "nugget", "dust", "gem", "diamond", "emerald", "coal", "charcoal", "quartz", "shard", "stick", "string", "leather", "feather", "flint", "bone", "gunpowder", "blaze_rod", "ender_pearl", "shulker_shell", "nautilus_shell", "heart_of_the_sea", "scrap", "debris", "resin", "slime_ball", "clay_ball", "brick", "nether_star")) return "材料";
    if (Has(c, "potion", "tipped_arrow", "experience_bottle", "enchanted_book", "book", "paper")) return "消耗品";
    return "杂项";
}

static bool Has(string value, params string[] parts) => parts.Any(p => value.Contains(p, StringComparison.Ordinal));

record RawItem(string Id, string Name, string Source);
record CatalogItem(string Id, string NamespaceId, string DisplayName, string Category, bool Obtainable, string? FilterReason, string Source);
record RuleSet(HashSet<string> ExactDeny, string[] PrefixDeny, string[] SuffixDeny, HashSet<string> ProtectedAllow);
