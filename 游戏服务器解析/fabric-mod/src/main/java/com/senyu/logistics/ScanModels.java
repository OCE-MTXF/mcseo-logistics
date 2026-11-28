package com.senyu.logistics;

import java.util.List;

/** Wire models mirroring the cloud /api/game/container-scan request. */
public final class ScanModels {
    private ScanModels() {
    }

    public static final class Position {
        public int x;
        public int y;
        public int z;

        public Position() {
        }

        public Position(int x, int y, int z) {
            this.x = x;
            this.y = y;
            this.z = z;
        }

        @Override
        public String toString() {
            return x + "," + y + "," + z;
        }
    }

    public static final class ContainerRecord {
        public String channelId;
        public Position containerPos;
        public String containerType;
        public String itemId;
        public int quantity;
        public boolean hasDifferentItems;

        public ContainerRecord() {
        }

        public ContainerRecord(String channelId, Position containerPos, String containerType,
                               String itemId, int quantity, boolean hasDifferentItems) {
            this.channelId = channelId;
            this.containerPos = containerPos;
            this.containerType = containerType;
            this.itemId = itemId;
            this.quantity = quantity;
            this.hasDifferentItems = hasDifferentItems;
        }
    }

    public static final class UploadPayload {
        public String serverId;
        public String scanId;
        public String channelId;
        public String dimension;
        public String capturedAt;
        public List<ContainerRecord> records;
    }

    public record ChannelScan(String channelId, String dimension, List<ContainerRecord> records,
                              int containers, int mixedContainers) {
    }

    public record ScanResult(List<ChannelScan> channels, long elapsedMillis) {
    }

    public record UploadResult(boolean success, int statusCode, String body) {
    }
}
