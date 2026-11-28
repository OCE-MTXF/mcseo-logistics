package com.senyu.logistics;

import net.minecraft.core.BlockPos;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.resources.Identifier;
import net.minecraft.resources.ResourceKey;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.Container;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.level.block.entity.BlockEntity;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.UUID;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * Polls the cloud Bot endpoint and executes transport tasks with a Carpet fake
 * player. The pathfinder is deliberately horizontal-only; if the source and
 * target containers require different feet Y levels, the task fails instead of
 * jumping or building.
 */
public final class FakePlayerTaskRunner {
    private static final Logger LOGGER = LoggerFactory.getLogger("senyu-logistics/fake-player");
    private static final ExecutorService IO = Executors.newSingleThreadExecutor(runnable -> {
        Thread thread = new Thread(runnable, "senyu-logistics-bot-io");
        thread.setDaemon(true);
        return thread;
    });

    private enum Stage { IDLE, SPAWNING, TO_SOURCE, TO_TARGET }

    private final ApiClient api = new ApiClient();
    private final Pathfinder pathfinder = new Pathfinder();
    private final AtomicBoolean polling = new AtomicBoolean(false);
    private MinecraftServer server;
    private ModConfig config;
    private BotTaskModels.BotTask task;
    private ServerLevel level;
    private ServerPlayer fakePlayer;
    private Stage stage = Stage.IDLE;
    private List<BlockPos> path = List.of();
    private int pathIndex;
    private BlockPos sourcePos;
    private BlockPos targetPos;
    private BlockPos sourceStand;
    private BlockPos targetStand;
    private String spawningName;
    private long nextPollTick;
    private long lastMoveTick;
    private long spawnStartTick;
    private int taskTicks;

    public FakePlayerTaskRunner(ModConfig config) {
        this.config = config;
    }

    public void updateConfig(ModConfig config) {
        this.config = config;
    }

    public void shutdown() {
        cleanup();
    }

    public boolean isBusy() {
        return stage != Stage.IDLE;
    }

    public String status() {
        if (stage == Stage.IDLE) return "idle";
        return stage + " task=" + (task == null ? "-" : task.taskId) + " path=" + pathIndex + "/" + path.size();
    }

    public void tick(MinecraftServer server) {
        this.server = server;
        if (!config.botEnabled) return;
        if (stage == Stage.IDLE) {
            if (!polling.get() && server.getTickCount() >= nextPollTick) {
                nextPollTick = server.getTickCount() + Math.max(20, config.botPollIntervalSeconds * 20L);
                pollAsync(server);
            }
            return;
        }

        if (stage == Stage.SPAWNING) {
            fakePlayer = server.getPlayerList().getPlayerByName(spawningName);
            if (fakePlayer == null) {
                if (server.getTickCount() - spawnStartTick > 200) {
                    fail("Carpet 假人创建超时（确认已安装 Carpet 并允许 /player 命令）");
                }
                return;
            }
            fakePlayer.getInventory().clearContent();
            stage = Stage.TO_SOURCE;
            pathIndex = 1;
            lastMoveTick = 0;
            LOGGER.info("假人 {} 已创建，开始前往木桶", spawningName);
            return;
        }

        if (fakePlayer == null || !fakePlayer.isAlive()) {
            fail("假人实体丢失");
            return;
        }
        taskTicks++;
        if (taskTicks > 20 * 60 * 10) {
            fail("任务超过10分钟未完成");
            return;
        }

        if (pathIndex < path.size()) {
            if (server.getTickCount() - lastMoveTick < 2) return;
            lastMoveTick = server.getTickCount();
            BlockPos node = path.get(pathIndex++);
            fakePlayer.teleportTo(node.getX() + 0.5, node.getY(), node.getZ() + 0.5);
            return;
        }

        if (stage == Stage.TO_SOURCE) {
            if (!pickup()) return;
            List<BlockPos> nextPath = pathfinder.find(level, sourceStand, targetStand, config.maxPathNodes);
            if (nextPath.isEmpty()) {
                fail("取货点到卸货点没有可行走平面路径");
                return;
            }
            LOGGER.info("寻路（仅水平，不上下方块）：{} -> {}，{} 个节点", sourceStand, targetStand, nextPath.size());
            path = nextPath;
            pathIndex = 0;
            lastMoveTick = 0;
            stage = Stage.TO_TARGET;
            return;
        }

        if (stage == Stage.TO_TARGET) {
            if (!deliver()) return;
            completeTask();
        }
    }

    private void pollAsync(MinecraftServer server) {
        if (!polling.compareAndSet(false, true)) return;
        IO.submit(() -> {
            try {
                BotTaskModels.BotTask next = api.nextBotTask(config);
                if (next != null) {
                    server.execute(() -> beginTask(server, next));
                }
            } catch (Exception ex) {
                LOGGER.warn("拉取 Bot 任务失败：{}", ex.getMessage());
            } finally {
                polling.set(false);
            }
        });
    }

    private void beginTask(MinecraftServer server, BotTaskModels.BotTask next) {
        if (stage != Stage.IDLE) return;
        task = next;
        taskTicks = 0;
        lastMoveTick = 0;
        try {
            if (!"transport".equalsIgnoreCase(next.type)) {
                fail("当前 FakePlayer 执行器只处理 transport 任务，收到 " + next.type);
                return;
            }
            if (next.source == null || next.target == null || next.itemId == null || next.quantity <= 0) {
                fail("任务字段不完整");
                return;
            }
            Identifier sourceDim = Identifier.tryParse(next.source.dimension);
            Identifier targetDim = Identifier.tryParse(next.target.dimension);
            if (sourceDim == null || targetDim == null || !sourceDim.equals(targetDim)) {
                fail("源与目标必须位于同一维度");
                return;
            }
            ResourceKey<net.minecraft.world.level.Level> levelKey = ResourceKey.create(
                    net.minecraft.core.registries.Registries.DIMENSION, sourceDim);
            level = server.getLevel(levelKey);
            if (level == null) {
                fail("找不到维度 " + next.source.dimension);
                return;
            }
            sourcePos = new BlockPos(next.source.x, next.source.y, next.source.z);
            targetPos = new BlockPos(next.target.x, next.target.y, next.target.z);
            level.getChunk(sourcePos.getX() >> 4, sourcePos.getZ() >> 4);
            level.getChunk(targetPos.getX() >> 4, targetPos.getZ() >> 4);

            sourceStand = pathfinder.findAdjacentStand(level, sourcePos, null);
            targetStand = pathfinder.findAdjacentStand(level, targetPos, sourceStand);
            if (sourceStand == null) {
                fail("木桶周围没有可站立方块");
                return;
            }
            if (targetStand == null) {
                fail("卸货点周围没有可站立方块");
                return;
            }
            if (sourceStand.getY() != targetStand.getY()) {
                fail("源容器和目标容器站立高度不同，本寻路禁止上下方块");
                return;
            }

            BlockPos start = readSpawnPoint();
            if (start == null || !pathfinder.isWalkable(level, start)) start = sourceStand;
            if (start.getY() != sourceStand.getY()) {
                fail("配置的假人出生点与容器高度不同，本寻路禁止上下方块");
                return;
            }
            List<BlockPos> initialPath = pathfinder.find(level, start, sourceStand, config.maxPathNodes);
            if (initialPath.isEmpty()) {
                fail("出生点到木桶没有可行走平面路径");
                return;
            }
            LOGGER.info("寻路（仅水平，不上下方块）：{} -> {}，{} 个节点", start, sourceStand, initialPath.size());

            String fakeName = fakeName(next.taskId);
            removeOldFake(server, fakeName);
            String command = String.format(Locale.ROOT,
                    "player %s spawn at %.2f %d %.2f facing 0 0 in %s",
                    fakeName, start.getX() + 0.5, start.getY(), start.getZ() + 0.5, next.source.dimension);
            server.getCommands().performPrefixedCommand(server.createCommandSourceStack(), command);
            spawningName = fakeName;
            spawnStartTick = server.getTickCount();
            path = initialPath;
            pathIndex = 0;
            stage = Stage.SPAWNING;
            LOGGER.info("接受任务 {}：{} × {}，假人 {}，源 {} -> 目标 {}",
                    next.taskId, next.itemId, next.quantity, fakeName, sourcePos, targetPos);
            sendStatusAsync("in_transit", null);
        } catch (Exception ex) {
            LOGGER.error("启动任务异常 task=" + (task == null ? "-" : task.taskId), ex);
            fail("启动任务失败：" + ex.getMessage());
        }
    }

    private boolean pickup() {
        Container container = containerAt(sourcePos);
        if (container == null) {
            fail("源坐标不是可访问的容器");
            return false;
        }
        String wanted = canonicalItem(task.itemId);
        int remaining = task.quantity;
        for (int slot = 0; slot < container.getContainerSize() && remaining > 0; slot++) {
            ItemStack stack = container.getItem(slot);
            if (stack.isEmpty() || !matchesItem(stack, wanted)) continue;
            int take = Math.min(remaining, stack.getCount());
            ItemStack removed = container.removeItem(slot, take);
            int leftover = insertIntoInventory(fakePlayer, removed);
            int moved = take - leftover;
            remaining -= moved;
            if (leftover > 0) {
                returnToContainer(container, removed.copyWithCount(leftover));
                fail("假人背包空间不足");
                return false;
            }
        }
        if (remaining > 0) {
            returnCarriedToSource(container);
            fail("木桶中物品不足，缺少 " + remaining + " 个 " + task.itemId);
            return false;
        }
        LOGGER.info("假人 {} 从 {} 取货 {} × {}", fakePlayer.getScoreboardName(), sourcePos, task.itemId, task.quantity);
        return true;
    }

    private boolean deliver() {
        Container target = containerAt(targetPos);
        String wanted = canonicalItem(task.itemId);
        if (target == null) {
            int dropped = 0;
            for (int slot = 0; slot < fakePlayer.getInventory().getContainerSize(); slot++) {
                ItemStack stack = fakePlayer.getInventory().getItem(slot);
                if (stack.isEmpty() || !matchesItem(stack, wanted)) continue;
                dropped += stack.getCount();
                fakePlayer.drop(stack, false);
                fakePlayer.getInventory().setItem(slot, ItemStack.EMPTY);
            }
            if (dropped < task.quantity) {
                fail("目标区域卸货数量不足，实际 " + dropped);
                return false;
            }
            LOGGER.info("假人 {} 在目标区域 {} 卸货 {} 个", fakePlayer.getScoreboardName(), targetPos, dropped);
            return true;
        }
        for (int slot = 0; slot < fakePlayer.getInventory().getContainerSize(); slot++) {
            ItemStack stack = fakePlayer.getInventory().getItem(slot);
            if (stack.isEmpty() || !matchesItem(stack, wanted)) continue;
            int leftover = insertIntoContainer(target, stack);
            if (leftover > 0) {
                fakePlayer.getInventory().setItem(slot, stack.copyWithCount(leftover));
                returnCarriedToSource(containerAt(sourcePos));
                fail("目标容器空间不足，剩余 " + leftover + " 个");
                return false;
            }
            fakePlayer.getInventory().setItem(slot, ItemStack.EMPTY);
        }
        fakePlayer.getInventory().clearContent();
        LOGGER.info("假人 {} 在 {} 卸货完成", fakePlayer.getScoreboardName(), targetPos);
        return true;
    }

    private Container containerAt(BlockPos pos) {
        BlockEntity blockEntity = level.getBlockEntity(pos);
        return blockEntity instanceof Container container ? container : null;
    }

    private int insertIntoInventory(ServerPlayer player, ItemStack stack) {
        int remaining = stack.getCount();
        int max = Math.max(1, stack.getMaxStackSize());
        var inventory = player.getInventory();
        for (int slot = 0; slot < inventory.getContainerSize() && remaining > 0; slot++) {
            ItemStack existing = inventory.getItem(slot);
            if (existing.isEmpty()) {
                int amount = Math.min(max, remaining);
                inventory.setItem(slot, stack.copyWithCount(amount));
                remaining -= amount;
            } else if (ItemStack.isSameItemSameComponents(existing, stack) && existing.getCount() < max) {
                int amount = Math.min(max - existing.getCount(), remaining);
                inventory.setItem(slot, existing.copyWithCount(existing.getCount() + amount));
                remaining -= amount;
            }
        }
        return remaining;
    }

    private int insertIntoContainer(Container container, ItemStack stack) {
        int remaining = stack.getCount();
        int max = Math.max(1, stack.getMaxStackSize());
        for (int slot = 0; slot < container.getContainerSize() && remaining > 0; slot++) {
            ItemStack existing = container.getItem(slot);
            if (existing.isEmpty()) {
                int amount = Math.min(max, remaining);
                container.setItem(slot, stack.copyWithCount(amount));
                remaining -= amount;
            } else if (ItemStack.isSameItemSameComponents(existing, stack) && existing.getCount() < max) {
                int amount = Math.min(max - existing.getCount(), remaining);
                container.setItem(slot, existing.copyWithCount(existing.getCount() + amount));
                remaining -= amount;
            }
        }
        container.setChanged();
        return remaining;
    }

    private void returnCarriedToSource(Container source) {
        if (fakePlayer == null || source == null) return;
        for (int slot = 0; slot < fakePlayer.getInventory().getContainerSize(); slot++) {
            ItemStack stack = fakePlayer.getInventory().getItem(slot);
            if (stack.isEmpty()) continue;
            int leftover = insertIntoContainer(source, stack);
            fakePlayer.getInventory().setItem(slot, leftover > 0 ? stack.copyWithCount(leftover) : ItemStack.EMPTY);
        }
    }

    private void returnToContainer(Container container, ItemStack stack) {
        insertIntoContainer(container, stack);
    }

    private void completeTask() {
        sendStatusAsync("completed", null);
        cleanup();
    }

    private void fail(String reason) {
        LOGGER.warn("假人任务失败：{}", reason);
        abortCarriedItems();
        if (task != null) sendStatusAsync("failed", reason);
        cleanup();
    }

    private void abortCarriedItems() {
        if (fakePlayer == null || sourcePos == null) return;
        Container source = containerAt(sourcePos);
        if (source != null) {
            returnCarriedToSource(source);
        } else {
            for (int slot = 0; slot < fakePlayer.getInventory().getContainerSize(); slot++) {
                ItemStack stack = fakePlayer.getInventory().getItem(slot);
                if (!stack.isEmpty()) {
                    fakePlayer.drop(stack, false);
                    fakePlayer.getInventory().setItem(slot, ItemStack.EMPTY);
                }
            }
        }
    }

    private void sendStatusAsync(String status, String reason) {
        BotTaskModels.BotTask current = task;
        if (current == null) return;
        IO.submit(() -> {
            try {
                api.sendBotStatus(config, current.taskId, status, reason);
            } catch (Exception ex) {
                LOGGER.warn("回传 Bot 状态失败：{}", ex.getMessage());
            }
        });
    }

    private void cleanup() {
        if (fakePlayer != null) {
            try {
                fakePlayer.getInventory().clearContent();
                fakePlayer.discard();
                if (server != null) {
                    server.getPlayerList().remove(fakePlayer);
                }
            } catch (Exception ex) {
                LOGGER.warn("清理假人失败：{}", ex.getMessage());
            }
        }
        fakePlayer = null;
        level = null;
        task = null;
        stage = Stage.IDLE;
        path = List.of();
        pathIndex = 0;
        sourcePos = null;
        targetPos = null;
        sourceStand = null;
        targetStand = null;
        spawningName = null;
    }

    private void removeOldFake(MinecraftServer server, String name) {
        ServerPlayer old = server.getPlayerList().getPlayerByName(name);
        if (old != null) {
            try {
                old.getInventory().clearContent();
                old.discard();
                server.getPlayerList().remove(old);
            } catch (Exception ex) {
                LOGGER.warn("清理旧假人 {} 失败：{}", name, ex.getMessage());
            }
        }
    }

    private String fakeName(String taskId) {
        String prefix = config.fakePlayerNamePrefix == null || config.fakePlayerNamePrefix.isBlank()
                ? "mcseo" : config.fakePlayerNamePrefix.replaceAll("[^A-Za-z0-9_]", "");
        String suffix = taskId == null ? UUID.randomUUID().toString().replace("-", "").substring(0, 6) : taskId.replaceAll("[^A-Za-z0-9]", "");
        if (suffix.length() > 6) suffix = suffix.substring(suffix.length() - 6);
        String name = prefix + suffix;
        return name.length() > 16 ? name.substring(0, 16) : name;
    }

    private BlockPos readSpawnPoint() {
        int[] spawn = config.fakePlayerSpawn;
        if (spawn == null || spawn.length != 3) return null;
        return new BlockPos(spawn[0], spawn[1], spawn[2]);
    }

    private static String canonicalItem(String itemId) {
        String value = itemId == null ? "" : itemId.trim();
        return value.startsWith("minecraft:") ? value.substring("minecraft:".length()) : value;
    }

    private static boolean matchesItem(ItemStack stack, String wanted) {
        String actual = BuiltInRegistries.ITEM.getKey(stack.getItem()).toString();
        return actual.equals(wanted) || actual.equals("minecraft:" + wanted);
    }
}
