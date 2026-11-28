package com.senyu.logistics;

import net.minecraft.core.BlockPos;
import net.minecraft.server.level.ServerLevel;
import net.minecraft.world.level.block.state.BlockState;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.PriorityQueue;
import java.util.Set;

/**
 * Self-contained, allocation-conscious A* on a single Y plane.
 *
 * It deliberately never creates diagonal or vertical moves: every path step is
 * a four-neighbour block step at the same feet Y. A node is walkable only when
 * both the feet and head cells are empty and the block below has a collision
 * shape. No jumping, stairs, ladders, water, or block breaking is used.
 */
public final class Pathfinder {
    private static final int[][] DIRECTIONS = {{1, 0}, {-1, 0}, {0, 1}, {0, -1}};

    public List<BlockPos> find(ServerLevel level, BlockPos start, BlockPos goal, int maxNodes) {
        if (start.getY() != goal.getY()) return List.of();
        if (!isWalkable(level, start) || !isWalkable(level, goal)) return List.of();
        if (start.equals(goal)) return List.of(start);

        long startKey = key(start.getX(), start.getZ());
        long goalKey = key(goal.getX(), goal.getZ());
        Map<Long, Integer> gScore = new HashMap<>(256);
        Map<Long, Long> cameFrom = new HashMap<>(256);
        Set<Long> closed = new HashSet<>(256);
        PriorityQueue<OpenNode> open = new PriorityQueue<>((a, b) -> {
            int byF = Integer.compare(a.f, b.f);
            return byF != 0 ? byF : Integer.compare(a.g, b.g);
        });
        gScore.put(startKey, 0);
        open.add(new OpenNode(start.getX(), start.getZ(), 0, heuristic(start, goal)));

        int expanded = 0;
        while (!open.isEmpty() && expanded++ < maxNodes) {
            OpenNode current = open.poll();
            long currentKey = key(current.x, current.z);
            if (!closed.add(currentKey)) continue;
            if (currentKey == goalKey) return reconstruct(cameFrom, start, goal, current.x, current.z);

            for (int[] direction : DIRECTIONS) {
                int nx = current.x + direction[0];
                int nz = current.z + direction[1];
                BlockPos next = new BlockPos(nx, start.getY(), nz);
                long nextKey = key(nx, nz);
                if (closed.contains(nextKey) || !isWalkable(level, next)) continue;
                int tentative = current.g + 1;
                Integer known = gScore.get(nextKey);
                if (known != null && tentative >= known) continue;
                gScore.put(nextKey, tentative);
                cameFrom.put(nextKey, currentKey);
                open.add(new OpenNode(nx, nz, tentative, heuristic(next, goal)));
            }
        }
        return List.of();
    }

    public boolean isWalkable(ServerLevel level, BlockPos feetPos) {
        BlockPos headPos = feetPos.above();
        BlockPos floorPos = feetPos.below();
        BlockState feet = level.getBlockState(feetPos);
        BlockState head = level.getBlockState(headPos);
        BlockState floor = level.getBlockState(floorPos);
        if (!feet.getCollisionShape(level, feetPos).isEmpty()) return false;
        if (!head.getCollisionShape(level, headPos).isEmpty()) return false;
        if (!level.getFluidState(feetPos).isEmpty() || !level.getFluidState(headPos).isEmpty()) return false;
        if (floor.getCollisionShape(level, floorPos).isEmpty()) return false;
        return level.getFluidState(floorPos).isEmpty();
    }

    public BlockPos findAdjacentStand(ServerLevel level, BlockPos containerPos, BlockPos preferred) {
        BlockPos best = null;
        int bestDistance = Integer.MAX_VALUE;
        for (int[] direction : DIRECTIONS) {
            BlockPos candidate = new BlockPos(containerPos.getX() + direction[0], containerPos.getY(), containerPos.getZ() + direction[1]);
            if (!isWalkable(level, candidate)) continue;
            int distance = preferred == null ? 0 : Math.abs(candidate.getX() - preferred.getX()) + Math.abs(candidate.getZ() - preferred.getZ());
            if (distance < bestDistance) {
                best = candidate;
                bestDistance = distance;
            }
        }
        return best;
    }

    private static List<BlockPos> reconstruct(Map<Long, Long> cameFrom, BlockPos start, BlockPos goal, int x, int z) {
        List<BlockPos> reversed = new ArrayList<>();
        long currentKey = key(x, z);
        long startKey = key(start.getX(), start.getZ());
        while (currentKey != startKey) {
            reversed.add(new BlockPos(x, goal.getY(), z));
            Long parent = cameFrom.get(currentKey);
            if (parent == null) return List.of();
            currentKey = parent;
            x = (int) (parent >> 32);
            z = (int) parent.longValue();
        }
        reversed.add(start);
        Collections.reverse(reversed);
        return reversed;
    }

    private static int heuristic(BlockPos current, BlockPos goal) {
        return Math.abs(current.getX() - goal.getX()) + Math.abs(current.getZ() - goal.getZ());
    }

    private static long key(int x, int z) {
        return (((long) x) << 32) ^ (z & 0xffffffffL);
    }

    private record OpenNode(int x, int z, int g, int f) {
    }
}
