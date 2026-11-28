# mcseo全物品物流系统 API 文档

默认地址：`http://127.0.0.1:8787`  
所有请求和响应均为 UTF-8 JSON，时间使用 UTC ISO-8601。开放查询接口见 [OPEN_API.md](OPEN_API.md)。错误响应：

```json
{ "code": "validation_error", "message": "字段 gameId 不能为空。" }
```

## 1. 认证

### 管理员

`POST /api/admin/login`

```json
{ "username": "admin", "password": "Admin@123456" }
```

响应包含 `token`、`csrfToken`、`username`、`expiresAt`，并设置 `admin_session` HttpOnly Cookie。后续管理员请求携带 Cookie；所有 `POST/PATCH/DELETE` 管理请求同时携带：

```http
X-CSRF-Token: <csrfToken>
```

`POST /api/admin/logout`、`GET /api/admin/me` 同属管理员会话接口。

### Bot

```http
Authorization: Bearer <BOT_TOKEN>
```

默认演示 token 为 `demo-bot-token-2026`，可在 `/api/admin/servers` 查看服务器绑定状态。

### 游戏服

所有 `/api/game/*` 请求必须携带：

```http
X-Server-Id: demo-server
X-Timestamp: 1700000000
X-Nonce: 32-character-random-hex
X-Signature: hex(HMAC-SHA256(serverKey, timestamp + "\n" + nonce + "\n" + rawBodyBytes))
```

时间窗 ±300 秒，nonce 落库防重放。GET 请求 body 为空字符串参与签名。

## 2. 物品

### GET `/api/items`

只返回过滤后可获取物品，字段稳定：

```json
{
  "items": [
    { "id": "stone", "namespaceId": "minecraft:stone", "displayName": "石头", "category": "建筑方块", "obtainable": true }
  ],
  "categories": ["建筑方块", "自然方块"],
  "total": 1558,
  "sourceUrl": "https://zh.minecraft.wiki/w/Java版数据值/物品ID",
  "sourceRevision": "builtin-2026-02"
}
```

过滤规则：默认剔除命令方块、结构方块、屏障、光源方块、刷怪笼、基岩、刷怪蛋、已移除/仅创造/仅命令/仅结构等物品；`end_portal_frame` 为固定保留例外。被过滤条目仍保留在数据库和样例文件中，`obtainable=false` 且有 `filterReason`，供管理员复核。

### 管理员物品接口

- `GET /api/admin/items`：全部物品及 `effectiveObtainable`、过滤原因。
- `PATCH /api/admin/items/{id}/filter`：body `{"action":"allow"|"deny","note":"..."}`；`end_portal_frame` 不可 deny。

## 3. 申请

### POST `/api/applications`

```json
{
  "gameId": "Steve",
  "requirement": "把 20 个石头送到基地仓库",
  "itemId": "stone",
  "quantity": 20,
  "source": {
    "serverId": "demo-server", "dimension": "minecraft:overworld",
    "x": 100, "y": 64, "z": 100, "containerType": "chest", "label": "主仓库"
  },
  "target": {
    "serverId": "demo-server", "dimension": "minecraft:overworld",
    "x": 200, "y": 70, "z": 200, "containerType": "chest", "label": "基地仓库"
  },
  "targetBlock": "chest"
}
```

返回 `ApplicationDto`，初始状态 `pending_approval`。必填：`gameId`、`requirement`、`itemId`、`quantity > 0`、源/目标位置。

查询：

- `GET /api/applications?gameId=Steve`
- `GET /api/applications/{id}?gameId=Steve`

### PATCH `/api/applications/{id}`

只在 `pending_approval` / `approved` 阶段允许：

```json
{ "gameId": "Steve", "target": { "...": "新目标" }, "quantity": 30, "targetBlock": "chest" }
```

### POST `/api/applications/{id}/cancel`

```json
{ "gameId": "Steve" }
```

只允许待审批/已批准。

### POST `/api/applications/{id}/change`

只在 `dispatched` / `executing` 阶段允许：

```json
{
  "gameId": "Steve",
  "newTarget": { "serverId": "demo-server", "dimension": "minecraft:overworld", "x": 310, "y": 70, "z": 310, "containerType": "barrel", "label": "新营地" },
  "newQuantity": 50,
  "targetBlock": "barrel"
}
```

申请状态转 `change_pending`，生成待后台审批的变更申请。

### POST `/api/applications/{id}/terminate`

```json
{ "gameId": "Steve", "reason": "不再需要该批物品，请终止并回收" }
```

生成终止申请，管理员审批后按阶段进入取消/终止/回收流程。

## 4. 管理审批

- `GET /api/admin/applications?status=`
- `GET /api/admin/applications/{id}`
- `POST /api/admin/applications/{id}/approve`：body `{"reason":"可选备注"}`。通过后自动尝试下发并预扣库存；库存不足时保持 `approved` 并产生告警。
- `POST /api/admin/applications/{id}/reject`：`{"reason":"必填拒绝原因"}`
- `POST /api/admin/applications/{id}/dispatch`：重试下发。
- `POST /api/admin/applications/{id}/force-terminate`：`{"reason":"必填原因"}`，记录操作人并跳过终止审批。

变更：

- `GET /api/admin/changes?status=`
- `POST /api/admin/changes/{id}/approve`
- `POST /api/admin/changes/{id}/reject`：`{"reason":"必填"}`

终止：

- `GET /api/admin/terminations?status=`
- `POST /api/admin/terminations/{id}/approve`
- `POST /api/admin/terminations/{id}/reject`

回收与差额：

- `GET /api/admin/recoveries?status=`
- `POST /api/admin/recoveries/{id}/retry`
- `GET /api/admin/discrepancies?status=`
- `POST /api/admin/discrepancies/{id}/resolve`：`{"resolution":"restore"|"write_off","note":"..."}`

## 5. 状态机

`pending_approval → approved → dispatched → executing → completed`

旁路：`rejected`、`cancelled`、`change_pending`、`terminating`、`recycling`、`terminated`、`execution_failed`。

- 终端状态：`completed`、`rejected`、`cancelled`、`terminated`、`execution_failed`。
- `change_pending` 保存原状态，变更拒绝/超时后恢复。
- `terminating` 只能从 `dispatched` / `executing` 进入。
- 所有状态变化写入 `application_events`，所有管理动作写入 `audit_logs`。

## 6. 库存与储量

- `GET /api/admin/storage`：库存聚合数组，字段含 `serverId/dimension/x/y/z/containerType/itemId/reportedQty/availableQty/frozenQty/discrepancyQty/version/updatedAt`。
- `POST /api/game/storage/upload`（签名）：body `GameStorageUploadRequest`，包含 `scanId`、`dimension`、`chunkIndex`、`chunkCount`、`replaceContainer` 和 `containers[]`；槽位按 `server+dimension+xyz+container+slot+item` 幂等 upsert。
- 规则：
  - 下发时 `available -= qty`、`frozen += qty`。
  - 完成时 `frozen -= qty`（核销）。
  - 失败/终止按实际未搬出数量释放回 `available`。
  - 回收按实际回收量增加 `available`、核销对应 `frozen`；差额转 `discrepancy` 并告警，不被储量校正覆盖。

### POST `/api/game/container-scan`（Fabric Mod 使用，签名）

Fabric 服务端 mod 扫描配置区域后上传每个容器的物品汇总记录。`hasDifferentItems=true` 表示同一容器内出现超过一种物品 ID：

```json
{
  "serverId": "demo-server",
  "scanId": "a1b2c3d4e5f6",
  "channelId": "channel-1",
  "dimension": "minecraft:overworld",
  "capturedAt": "2026-11-13T16:00:00Z",
  "records": [
    {
      "channelId": "channel-1",
      "containerPos": { "x": 10, "y": 64, "z": 10 },
      "containerType": "minecraft:barrel",
      "itemId": "minecraft:stone",
      "quantity": 64,
      "hasDifferentItems": true
    }
  ]
}
```

响应：

```json
{
  "scanId": "a1b2c3d4e5f6",
  "channelId": "channel-1",
  "acceptedContainers": 1,
  "acceptedRecords": 1,
  "mixedContainers": 1
}
```

后端按 `channelId + dimension + containerPos` 聚合，写入 `channel_containers` / `channel_container_items`，并对混装容器写入 `container_mixed_items` 告警。未确认的同一容器相同告警会去重。

同时按 `容器 + 物品` 汇总写入 `inventory_stock`：`reported = 该物品在该容器内的数量合计`，`available = max(0, reported - frozen - discrepancy)`；已存在则更新 `reported_qty` / `available_qty`、`version + 1`。若 `reported < frozen + discrepancy`（扫描值低于已冻结/已挂账数量）会写一条 `warning` 级 `reported_below_frozen` 告警，避免储量覆盖正在执行的任务。因此扫描到的容器可以直接被审批下发，不需要再调用 `POST /api/game/storage/upload`。

管理员查看：

- `GET /api/admin/channel-containers?serverId=&channelId=`
- `GET /api/admin/channel-scans?serverId=&channelId=&limit=100`

## 7. Bot 接口

- `GET /api/bot/tasks/next`：领取下一条任务，204 表示暂无。
- `GET /api/bot/tasks/{id}`：查询任务。
- `POST /api/bot/tasks/{taskId}/status`：`{"status":"in_transit"|"completed"|"failed","reason":"失败原因"}`。
- `POST /api/bot/target-ack`：`{"changeId":"CHG-...","accepted":true,"reason":null}`。
- `POST /api/bot/stop-report?applicationId=APP-...`：body `{"movedItems":[{"itemId":"stone","quantity":18,"actualLocation":{"serverId":"demo-server","dimension":"minecraft:overworld","x":104,"y":65,"z":102,"containerType":"chest","label":"临时点"}}],"note":"..."}`。
- `POST /api/bot/recovery/{taskId}/complete`：`{"recoveredQuantity":14,"note":"差额4"}`。

Bot 任务字段：`taskId、applicationId、type、serverId、source、target、targetBlock、itemId、quantity、changeQuantity、changeId、status、brokerMessageId、createdAt、payload`。

## 8. 游戏服接口

- `POST /api/game/heartbeat`：`{"serverId":"demo-server","version":"1.0.0","projectionFile":"..."}`
- `GET /api/game/commands/next`：返回待执行区域解析命令。
- `POST /api/game/commands/{id}/progress`：`{"status":"running","message":"...","percent":40}`
- `POST /api/game/commands/{id}/complete`：`{"success":true,"message":"...","resultJson":"..."}`

管理员：

- `GET /api/admin/servers`
- `POST /api/admin/servers/{id}/parse`：`{"dimension":"minecraft:overworld","x":100,"y":64,"z":100,"radius":32}`
- `POST /api/admin/servers/{id}/rotate-key`：返回新 key，仅显示一次。

## 9. 队列与系统

- `GET /api/admin/queue`：`{stats, messages}`。
- `GET /api/admin/queue/messages?status=`
- `POST /api/admin/queue/{id}/requeue`：死信/已投递消息重投。
- `GET /api/admin/events`：SSE，事件名 `stats`，2 秒推送队列统计、告警数、服务器在线状态。
- `GET /api/admin/audits?limit=100`
- `GET /api/admin/alerts?acknowledged=false`
- `GET /api/health`

消息队列字段：`type`（transport/retarget/stop/recovery/dispatch）、`priority`、`partitionKey`、`applicationId`、`taskId`、`serverId`、`source`、`target`、`payload`、`createdAt`、`status`、`attempts`、`lastError`。
