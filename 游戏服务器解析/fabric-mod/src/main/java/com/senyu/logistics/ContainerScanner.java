package com.senyu.logistics;

import com.senyu.logistics.ScanModels.ScanResult;
import net.minecraft.core.BlockPos;
import net.minecraft.core.registries.BuiltInRegistries;
import net.minecraft.resources.Identifier;
import net.minecraft.resources.ResourceKey;
import net.minecraft.server.MinecraftServer;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.Container;
import net.minecraft.world.item.ItemStack;
import net.minecraft.world.level.block.Block;
import net.minecraft.world.level.block.entity.BlockEntity;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.IdentityHashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;

/**
 * Server-thread scanner. It walks every block in each configured inclusive
 * cuboid, filters container block IDs, and emits one record per distinct item
 * type found in a container.
 */
public final class ContainerScanner {
    private static final Logger LOGGER = LoggerFactory.getLogger("senyu-logistics/scanner");

    public ScanResult scan(MinecraftServer server, ModConfig config, String onlyChannelId) {
        long started = System.currentTimeMillis();
        List<ScanModels.ChannelScan> channels = new ArrayList<>();

        for (ModConfig.Channel channel : config.channels) {
            if (!channel.enabled) continue;
            if (onlyChannelId != null && !onlyChannelId.equalsIgnoreCase(channel.channelId)) continue;

            Identifier dimensionId = Identifier.tryParse(channel.dimension);
            if (dimensionId == null) {
                LOGGER.warn("通道 {} 的维度无效：{}", channel.channelId, channel.dimension);
                continue;
            }
            ServerLevel level = server.getLevel(ResourceKey.create(net.minecraft.core.registries.Registries.DIMENSION, dimensionId));
            if (level == null) {
                LOGGER.warn("找不到维度 {}（通道 {}）", channel.dimension, channel.channelId);
                continue;
            }

            Set<String> seenContainers = new HashSet<>();
            List<ScanModels.ContainerRecord> records = new ArrayList<>();
            int containers = 0;
            int mixedContainers = 0;
            Set<String> allowedContainers = new HashSet<>(channel.containerTypes == null ? List.of() : channel.containerTypes);
            // Empty values cache block types rejected by this channel's allowlist.
            Map<Block, Optional<String>> allowedBlockIds = new IdentityHashMap<>();

            for (ModConfig.Region region : channel.regions) {
                if (region == null || !region.enabled) continue;
                int minX = Math.min(region.from[0], region.to[0]);
                int minY = Math.min(region.from[1], region.to[1]);
                int minZ = Math.min(region.from[2], region.to[2]);
                int maxX = Math.max(region.from[0], region.to[0]);
                int maxY = Math.max(region.from[1], region.to[1]);
                int maxZ = Math.max(region.from[2], region.to[2]);
                long volume = ((long) maxX - minX + 1) * ((long) maxY - minY + 1) * ((long) maxZ - minZ + 1);
                if (volume > config.maxVolume) {
                    LOGGER.warn("区域 {} 体积 {} 超过 maxVolume={}，已跳过", region.name, volume, config.maxVolume);
                    continue;
                }

                Set<Long> loadedChunks = new HashSet<>();
                for (BlockPos mutable : BlockPos.betweenClosed(minX, minY, minZ, maxX, maxY, maxZ)) {
                    BlockPos pos = mutable.immutable();
                    long chunkKey = (((long) pos.getX() >> 4) << 32) ^ ((pos.getZ() >> 4) & 0xffffffffL);
                    if (loadedChunks.add(chunkKey)) {
                        try {
                            level.getChunk(pos.getX() >> 4, pos.getZ() >> 4);
                        } catch (Exception ex) {
                            LOGGER.warn("加载区块失败 {}:{}", pos.getX() >> 4, pos.getZ() >> 4, ex);
                        }
                    }

                    Block block = level.getBlockState(pos).getBlock();
                    String blockId = null;
                    if (!allowedContainers.isEmpty()) {
                        Optional<String> cachedBlockId = allowedBlockIds.get(block);
                        if (cachedBlockId == null) {
                            String registryId = BuiltInRegistries.BLOCK.getKey(block).toString();
                            cachedBlockId = allowedContainers.contains(registryId) ? Optional.of(registryId) : Optional.empty();
                            allowedBlockIds.put(block, cachedBlockId);
                        }
                        if (cachedBlockId.isEmpty()) continue;
                        blockId = cachedBlockId.get();
                    }

                    BlockEntity blockEntity = level.getBlockEntity(pos);
                    if (!(blockEntity instanceof Container container)) continue;

                    Map<String, Integer> itemCounts = new LinkedHashMap<>();
                    for (int slot = 0; slot < container.getContainerSize(); slot++) {
                        ItemStack stack = container.getItem(slot);
                        if (stack == null || stack.isEmpty()) continue;
                        String itemId = BuiltInRegistries.ITEM.getKey(stack.getItem()).toString();
                        itemCounts.merge(itemId, stack.getCount(), Integer::sum);
                    }
                    if (itemCounts.isEmpty()) continue;

                    String containerKey = channel.channelId + "|" + channel.dimension + "|" + pos.getX() + "," + pos.getY() + "," + pos.getZ();
                    if (!seenContainers.add(containerKey)) continue;

                    if (blockId == null) {
                        blockId = BuiltInRegistries.BLOCK.getKey(block).toString();
                    }
                    containers++;
                    boolean mixed = itemCounts.size() > 1;
                    if (mixed) mixedContainers++;
                    String channelId = channel.channelId;
                    for (Map.Entry<String, Integer> entry : itemCounts.entrySet()) {
                        records.add(new ScanModels.ContainerRecord(
                                channelId,
                                new ScanModels.Position(pos.getX(), pos.getY(), pos.getZ()),
                                blockId,
                                entry.getKey(),
                                entry.getValue(),
                                mixed));
                    }
                }
            }

            channels.add(new ScanModels.ChannelScan(channel.channelId, channel.dimension, records, containers, mixedContainers));
            LOGGER.info("通道 {} 扫描完成：{} 个容器，{} 个混装容器，{} 条物品记录",
                    channel.channelId, containers, mixedContainers, records.size());
        }
        return new ScanModels.ScanResult(channels, System.currentTimeMillis() - started);
    }
}
