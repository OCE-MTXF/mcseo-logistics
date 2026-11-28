using System.Text.Json;
using Logistics.Api.Infrastructure;

namespace Logistics.Tests;

public class CoreTests
{
    [Theory]
    [InlineData("minecraft:stone", "stone")]
    [InlineData("STONE", "STONE")]
    [InlineData(" minecraft:oak_log ", "oak_log")]
    public void ItemIdNormalization_StripsMinecraftPrefix(string input, string expected)
    {
        Assert.Equal(expected, Normalization.ItemId(input));
    }

    [Theory]
    [InlineData("minecraft:chest", "chest")]
    [InlineData("barrel", "barrel")]
    public void ContainerNormalization_StripsMinecraftPrefix(string input, string expected)
    {
        Assert.Equal(expected, Normalization.ContainerType(input));
    }

    [Fact]
    public void Hmac_IsStableAndHex()
    {
        var signature = Hashing.HmacHex("demo-game-key-2026", "1700000000\nabc\n{}");
        Assert.Equal(64, signature.Length);
        Assert.Matches("^[0-9a-f]+$", signature);
        Assert.Equal(signature, Hashing.HmacHex("demo-game-key-2026", "1700000000\nabc\n{}"));
        Assert.NotEqual(signature, Hashing.HmacHex("other-key", "1700000000\nabc\n{}"));
    }

    [Fact]
    public void SampleCatalog_IsFilteredAndStable()
    {
        var path = FindFile("网页后端", "data", "items.sample.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var items = document.RootElement.EnumerateArray().ToList();
        Assert.True(items.Count > 1000, "样例物品数量应大于 1000");
        var ids = items.Select(x => x.GetProperty("id").GetString()).ToHashSet(StringComparer.Ordinal);
        // The catalog keeps filtered entries with obtainable=false/filterReason so the admin can review them.
        foreach (var filteredId in new[] { "command_block", "barrier", "zombie_spawn_egg" })
        {
            Assert.Contains(filteredId, ids);
            var filtered = items.Single(x => x.GetProperty("id").GetString() == filteredId);
            Assert.False(filtered.GetProperty("obtainable").GetBoolean(), filteredId + " should be filtered");
            Assert.False(string.IsNullOrWhiteSpace(filtered.GetProperty("filterReason").GetString()), filteredId + " should have a filter reason");
        }
        Assert.Contains("end_portal_frame", ids);
        var endFrame = items.Single(x => x.GetProperty("id").GetString() == "end_portal_frame");
        Assert.True(endFrame.GetProperty("obtainable").GetBoolean());
        foreach (var item in items)
        {
            foreach (var field in new[] { "id", "namespaceId", "displayName", "category", "obtainable" })
                Assert.True(item.TryGetProperty(field, out _), "缺少字段 " + field);
        }
    }

    private static string FindFile(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(new[] { dir.FullName }.Concat(relativeParts).ToArray());
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException(string.Join('/', relativeParts));
    }
}
