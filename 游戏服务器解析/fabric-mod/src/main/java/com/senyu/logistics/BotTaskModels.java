package com.senyu.logistics;

/** DTOs returned by the existing cloud Bot task endpoint. */
public final class BotTaskModels {
    private BotTaskModels() {
    }

    public static final class BotTask {
        public String taskId;
        public String applicationId;
        public String type;
        public String serverId;
        public BotLocation source;
        public BotLocation target;
        public String targetBlock;
        public String itemId;
        public int quantity;
        public Integer changeQuantity;
        public String changeId;
        public String status;
        public String brokerMessageId;
        public String createdAt;
    }

    public static final class BotLocation {
        public String serverId;
        public String dimension;
        public int x;
        public int y;
        public int z;
        public String containerType;
        public String label;
    }

    static final class BotStatusBody {
        String status;
        String reason;

        BotStatusBody(String status, String reason) {
            this.status = status;
            this.reason = reason;
        }
    }
}
