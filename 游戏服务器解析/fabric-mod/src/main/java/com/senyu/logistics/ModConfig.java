package com.senyu.logistics;

import com.google.gson.Gson;
import com.google.gson.GsonBuilder;
import com.google.gson.JsonParseException;
import net.fabricmc.loader.api.FabricLoader;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.io.IOException;
import java.io.Reader;
import java.io.Writer;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.List;

/**
 * JSON configuration. The file is created on first server start at
 * {@code config/senyu-logistics.json}. Coordinates are inclusive block positions.
 */
public final class ModConfig {
    private static final Logger LOGGER = LoggerFactory.getLogger("senyu-logistics/config");
    private static final Gson GSON = new GsonBuilder().setPrettyPrinting().create();

    public String serverId = "demo-server";
    public String serverKey = "demo-game-key-2026";
    public String apiBaseUrl = "http://127.0.0.1:8787";
    public boolean autoScan = true;
    public boolean scanOnStartup = true;
    public int scanIntervalSeconds = 60;
    public long maxVolume = 500_000L;
    public int requestTimeoutSeconds = 20;
    public boolean botEnabled = true;
    public String botToken = "demo-bot-token-2026";
    public int botPollIntervalSeconds = 2;
    public String fakePlayerNamePrefix = "mcseo";
    public int[] fakePlayerSpawn = null;
    public int maxPathNodes = 50_000;
    public String note = "通道可任意增加；每个通道的 regions 可填写任意多组坐标，from/to 为闭合长方体两个对角。botEnabled=true 时需要安装 Carpet Mod。";
    public List<Channel> channels = new ArrayList<>();

    public static ModConfig load(Path path) {
        if (!Files.exists(path)) {
            ModConfig defaults = defaults();
            save(path, defaults);
            LOGGER.info("已生成默认配置：{}", path);
            return defaults;
        }
        try (Reader reader = Files.newBufferedReader(path, StandardCharsets.UTF_8)) {
            ModConfig config = GSON.fromJson(reader, ModConfig.class);
            if (config == null) throw new JsonParseException("配置为空");
            config.normalize();
            save(path, config);
            return config;
        } catch (IOException | JsonParseException ex) {
            LOGGER.error("读取配置失败，将使用默认配置：{}", path, ex);
            ModConfig defaults = defaults();
            save(path, defaults);
            return defaults;
        }
    }

    public static void save(Path path, ModConfig config) {
        try {
            Files.createDirectories(path.getParent());
            try (Writer writer = Files.newBufferedWriter(path, StandardCharsets.UTF_8)) {
                GSON.toJson(config, writer);
            }
        } catch (IOException ex) {
            LOGGER.error("写入配置失败：{}", path, ex);
        }
    }

    public boolean validate() {
        if (serverId == null || serverId.isBlank()) return false;
        if (serverKey == null || serverKey.isBlank()) return false;
        if (apiBaseUrl == null || apiBaseUrl.isBlank()) return false;
        if (channels == null || channels.isEmpty()) return false;
        for (Channel channel : channels) {
            if (channel.channelId == null || channel.channelId.isBlank()) return false;
            if (channel.dimension == null || channel.dimension.isBlank()) return false;
        }
        return true;
    }

    public static ModConfig defaults() {
        ModConfig config = new ModConfig();
        config.channels.add(channel("channel-1", "全物品通道 1", 0));
        config.channels.add(channel("channel-2", "全物品通道 2", 100));
        config.channels.add(channel("channel-3", "全物品通道 3", 200));
        return config;
    }

    private static Channel channel(String id, String name, int xOffset) {
        Channel channel = new Channel();
        channel.channelId = id;
        channel.displayName = name;
        channel.dimension = "minecraft:overworld";
        channel.containerTypes = new ArrayList<>(List.of("minecraft:barrel"));
        channel.regions = new ArrayList<>();
        channel.regions.add(region("区域 1", true, xOffset, 0, 0, xOffset + 50, 10, 10));
        // 预留两对坐标区域，改成需要的范围后把 enabled 改为 true 即可。
        channel.regions.add(region("区域 2（预留）", false, 0, 0, 0, 0, 0, 0));
        channel.regions.add(region("区域 3（预留）", false, 0, 0, 0, 0, 0, 0));
        return channel;
    }

    private static Region region(String name, boolean enabled, int x1, int y1, int z1, int x2, int y2, int z2) {
        Region region = new Region();
        region.name = name;
        region.enabled = enabled;
        region.from = new int[]{x1, y1, z1};
        region.to = new int[]{x2, y2, z2};
        return region;
    }

    private void normalize() {
        if (channels == null) channels = new ArrayList<>();
        for (Channel channel : channels) {
            if (channel.dimension == null || channel.dimension.isBlank()) channel.dimension = "minecraft:overworld";
            if (channel.containerTypes == null) channel.containerTypes = new ArrayList<>(List.of("minecraft:barrel"));
            if (channel.regions == null) channel.regions = new ArrayList<>();
            for (Region region : channel.regions) {
                if (region.name == null || region.name.isBlank()) region.name = "未命名区域";
                if (region.from == null || region.from.length != 3) region.from = new int[]{0, 0, 0};
                if (region.to == null || region.to.length != 3) region.to = new int[]{0, 0, 0};
            }
        }
    }

    public static Path defaultPath() {
        return FabricLoader.getInstance().getConfigDir().resolve("senyu-logistics.json");
    }

    public static final class Channel {
        public String channelId;
        public String displayName;
        public boolean enabled = true;
        public String dimension = "minecraft:overworld";
        public List<String> containerTypes = new ArrayList<>(List.of("minecraft:barrel"));
        public List<Region> regions = new ArrayList<>();
    }

    public static final class Region {
        public String name;
        public boolean enabled = true;
        public int[] from = new int[]{0, 0, 0};
        public int[] to = new int[]{0, 0, 0};
    }
}
