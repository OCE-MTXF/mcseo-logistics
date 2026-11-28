package com.senyu.logistics;

import com.mojang.brigadier.CommandDispatcher;
import com.mojang.brigadier.arguments.StringArgumentType;
import com.mojang.brigadier.context.CommandContext;
import net.fabricmc.api.ModInitializer;
import net.fabricmc.fabric.api.command.v2.CommandRegistrationCallback;
import net.fabricmc.fabric.api.event.lifecycle.v1.ServerLifecycleEvents;
import net.fabricmc.fabric.api.event.lifecycle.v1.ServerTickEvents;
import net.fabricmc.loader.api.FabricLoader;
import net.minecraft.commands.CommandSourceStack;
import net.minecraft.commands.Commands;
import net.minecraft.network.chat.Component;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.permissions.Permissions;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.nio.file.Path;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Server-side Fabric entrypoint. The mod deliberately does not depend on any
 * client classes; install it in the server's mods directory and edit
 * config/senyu-logistics.json.
 */
public final class SenyuLogistics implements ModInitializer {
    public static final String MOD_ID = "senyu-logistics";
    public static final Logger LOGGER = LoggerFactory.getLogger(MOD_ID);

    private static final ContainerScanner SCANNER = new ContainerScanner();
    private static final ApiClient API = new ApiClient();
    private static final ExecutorService UPLOAD_EXECUTOR = Executors.newFixedThreadPool(2, runnable -> {
        Thread thread = new Thread(runnable, "senyu-logistics-upload");
        thread.setDaemon(true);
        return thread;
    });

    private ModConfig config;
    private Path configPath;
    private long lastAutoScanTick;
    private long lastHeartbeatTick;
    private FakePlayerTaskRunner fakePlayerRunner;

    @Override
    public void onInitialize() {
        configPath = FabricLoader.getInstance().getConfigDir().resolve("senyu-logistics.json");
        config = ModConfig.load(configPath);
        if (!config.validate()) {
            LOGGER.error("配置校验失败，请检查 {}", configPath);
        }
        fakePlayerRunner = new FakePlayerTaskRunner(config);
        if (config.botEnabled && !FabricLoader.getInstance().isModLoaded("carpet")) {
            LOGGER.warn("botEnabled=true 但未检测到 Carpet Mod；假人任务将无法启动。");
        }

        registerCommands();

        ServerLifecycleEvents.SERVER_STARTED.register(server -> {
            lastAutoScanTick = server.getTickCount();
            lastHeartbeatTick = server.getTickCount();
            if (config.validate()) {
                sendHeartbeatAsync();
                if (config.scanOnStartup) {
                    server.execute(() -> runScan(server, null, null));
                }
            }
        });

        ServerTickEvents.END_SERVER_TICK.register(server -> {
            if (!config.validate()) return;
            if (server.getTickCount() - lastHeartbeatTick >= 600L) {
                lastHeartbeatTick = server.getTickCount();
                sendHeartbeatAsync();
            }
            if (!config.autoScan) return;
            long interval = Math.max(20L, config.scanIntervalSeconds * 20L);
            if (server.getTickCount() - lastAutoScanTick < interval) return;
            lastAutoScanTick = server.getTickCount();
            runScan(server, null, null);
        });

        ServerTickEvents.END_SERVER_TICK.register(server -> {
            if (fakePlayerRunner != null) fakePlayerRunner.tick(server);
        });

        ServerLifecycleEvents.SERVER_STOPPING.register(server -> {
            if (fakePlayerRunner != null) fakePlayerRunner.shutdown();
        });

        LOGGER.info("mcseo全物品物流系统 Fabric 桥已加载；API={}；serverId={}；配置={}",
                config.apiBaseUrl, config.serverId, configPath);
    }

    private void registerCommands() {
        CommandRegistrationCallback.EVENT.register((CommandDispatcher<CommandSourceStack> dispatcher,
                                                    net.minecraft.commands.CommandBuildContext registryAccess,
                                                    Commands.CommandSelection environment) ->
                dispatcher.register(Commands.literal("senyu")
                        .requires(source -> source.permissions().hasPermission(Permissions.COMMANDS_GAMEMASTER))
                        .then(Commands.literal("scan")
                                .executes(context -> scanCommand(context, null))
                                .then(Commands.argument("channel", StringArgumentType.word())
                                        .executes(context -> scanCommand(context, StringArgumentType.getString(context, "channel")))))
                        .then(Commands.literal("reload")
                                .executes(this::reloadCommand))
                        .then(Commands.literal("status")
                                .executes(this::statusCommand))));
    }

    private int scanCommand(CommandContext<CommandSourceStack> context, String channelId) {
        if (!config.validate()) {
            context.getSource().sendFailure(Component.literal("[mcseo全物品物流系统] 配置无效，请检查 " + configPath));
            return 0;
        }
        CommandSourceStack source = context.getSource();
        ScanModels.ScanResult result = runScan(source.getServer(), channelId, source);
        return result == null ? 0 : Math.max(1, result.channels().size());
    }

    private int reloadCommand(CommandContext<CommandSourceStack> context) {
        config = ModConfig.load(configPath);
        lastAutoScanTick = context.getSource().getServer().getTickCount();
        if (fakePlayerRunner != null) fakePlayerRunner.updateConfig(config);
        context.getSource().sendSuccess(() -> Component.literal(
                "[mcseo全物品物流系统] 配置已重新加载，通道数=" + config.channels.size()), true);
        LOGGER.info("配置已重新加载：{}，通道数={}", configPath, config.channels.size());
        return 1;
    }

    private int statusCommand(CommandContext<CommandSourceStack> context) {
        StringBuilder builder = new StringBuilder();
        builder.append("[mcseo全物品物流系统] serverId=").append(config.serverId)
                .append("，API=").append(config.apiBaseUrl)
                .append("，自动扫描=").append(config.autoScan)
                .append("，间隔=").append(config.scanIntervalSeconds).append("s")
                .append("，假人任务=").append(config.botEnabled ? "启用" : "停用")
                .append("，执行器=").append(fakePlayerRunner == null ? "未初始化" : fakePlayerRunner.status());
        for (ModConfig.Channel channel : config.channels) {
            long activeRegions = channel.regions.stream().filter(region -> region.enabled).count();
            builder.append("\n- ").append(channel.channelId)
                    .append(" | ").append(channel.enabled ? "启用" : "停用")
                    .append(" | ").append(channel.dimension)
                    .append(" | 区域 ").append(activeRegions).append("/").append(channel.regions.size())
                    .append(" | 容器 ").append(String.join(",", channel.containerTypes));
        }
        context.getSource().sendSuccess(() -> Component.literal(builder.toString()), false);
        return 1;
    }

    private void sendHeartbeatAsync() {
        UPLOAD_EXECUTOR.submit(() -> {
            try {
                ScanModels.UploadResult result = API.heartbeat(config);
                if (!result.success()) {
                    LOGGER.warn("心跳失败：HTTP {} {}", result.statusCode(), result.body());
                }
            } catch (Exception ex) {
                LOGGER.warn("心跳请求异常：{}", ex.getMessage());
            }
        });
    }

    /** Runs the scan on the server thread, then uploads each channel off-thread. */
    private ScanModels.ScanResult runScan(MinecraftServer server, String onlyChannelId, CommandSourceStack source) {
        if (server == null) return null;
        if (!server.isRunning()) return null;
        try {
            long started = System.currentTimeMillis();
            ScanModels.ScanResult result = SCANNER.scan(server, config, onlyChannelId);
            if (source != null) {
                int records = result.channels().stream().mapToInt(channel -> channel.records().size()).sum();
                int mixed = result.channels().stream().mapToInt(ScanModels.ChannelScan::mixedContainers).sum();
                source.sendSuccess(() -> Component.literal(
                        "[mcseo全物品物流系统] 扫描完成：通道 " + result.channels().size() + "，物品记录 " + records +
                                "，混装容器 " + mixed + "，耗时 " + result.elapsedMillis() + "ms"), false);
            }
            for (ScanModels.ChannelScan channel : result.channels()) {
                if (channel.records().isEmpty()) {
                    LOGGER.info("通道 {} 没有物品记录，跳过上传", channel.channelId());
                    continue;
                }
                UPLOAD_EXECUTOR.submit(() -> {
                    try {
                        ScanModels.UploadResult upload = API.upload(config, channel.channelId(), channel.dimension(), channel.records());
                        if (upload.success()) {
                            LOGGER.info("通道 {} 上传成功：HTTP {} {}", channel.channelId(), upload.statusCode(), upload.body());
                        } else {
                            LOGGER.error("通道 {} 上传失败：HTTP {} {}", channel.channelId(), upload.statusCode(), upload.body());
                        }
                    } catch (Exception ex) {
                        LOGGER.error("通道 {} 上传异常", channel.channelId(), ex);
                    }
                });
            }
            LOGGER.info("扫描任务完成：{}，耗时 {}ms", config.serverId, System.currentTimeMillis() - started);
            return result;
        } catch (Exception ex) {
            LOGGER.error("扫描任务失败", ex);
            if (source != null) source.sendFailure(Component.literal("[mcseo全物品物流系统] 扫描失败：" + ex.getMessage()));
            return null;
        }
    }
}
