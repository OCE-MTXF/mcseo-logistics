# Fabric Mod 验证记录

验证日期：2026-11-14、2026-11-28（本地 Windows 环境）

## 构建

```text
> Task :remapJar
> Task :build
BUILD SUCCESSFUL in 38s
```

产物：

- `build/libs/senyu-logistics-fabric-1.0.0.jar`（28 KB）
- `build/libs/senyu-logistics-fabric-1.0.0-sources.jar`

## 实际 Fabric 服务端启动

使用 Gradle `runServer` 启动 Minecraft `1.21.11` + Fabric Loader `0.20.1`，加载日志包含：

```text
Loading Minecraft 1.21.11 with Fabric Loader 0.20.1
Loading 43 mods:
  - fabric-api 0.141.6+1.21.11
  - minecraft 1.21.11
  - senyu-logistics 1.0.0
mcseo全物品物流系统 Fabric 桥已加载；API=http://127.0.0.1:8787；serverId=demo-server
```

自动生成的 `config/senyu-logistics.json` 包含 3 个通道，每个通道 3 组坐标区域（其中 2 组为预留、默认 disabled）。

服务端心跳也已验证：后台 `/api/admin/servers` 返回 `demo-server` 状态 `online`，`lastSeenAt` 为本次启动时间。

## 实际区域扫描与上传

在服务端放置：

- `(0,0,0)` 木桶：`minecraft:stone` 64、`minecraft:dirt` 12
- `(2,0,0)` 木桶：`minecraft:oak_log` 8

执行 `/senyu scan channel-1` 后服务端输出：

```text
[senyu-logistics/scanner] 通道 channel-1 扫描完成：2 个容器，1 个混装容器，3 条物品记录
[senyu-logistics-upload] 通道 channel-1 上传成功：HTTP 200
{"scanId":"...","channelId":"channel-1","acceptedContainers":2,"acceptedRecords":3,"mixedContainers":1}
```

后端实测：

```json
[
  {
    "channelId": "channel-1",
    "x": 0, "y": 0, "z": 0,
    "itemKinds": 2,
    "totalQuantity": 76,
    "hasDifferentItems": true
  },
  {
    "channelId": "channel-1",
    "x": 2, "y": 0, "z": 0,
    "itemKinds": 1,
    "totalQuantity": 8,
    "hasDifferentItems": false
  }
]
```

并自动生成告警：

```text
container_mixed_items
通道 channel-1 的容器 (0,0,0) 检测到不同物品：stone×64、dirt×12，请检查该容器。
```

## Carpet 假人调度实测

同一 Fabric 服务端额外安装 Carpet `1.4.194+v251223` 后，通过后端创建并审批搬运任务：

```text
任务：TASK-B41DD0E2
物品：minecraft:stone × 32
源容器：100,64,100
目标容器：102,64,100
假人出生点：97,64,100
```

服务端日志：

```text
SenyuE8064B[local] logged in ... at (97.5, 64.0, 100.5)
假人 SenyuE8064B 从 100,64,100 取货 stone × 16
寻路（仅水平，不上下方块）：101,64,100 -> 101,64,100
假人 SenyuE8064B 在 102,64,100 卸货完成
```

后端申请 `APP-F848C8F2` 状态变为 `completed`，事件链包含 `execution_started -> completed`。

另外创建了目标在 `104,64,100` 的长路径任务（申请 `APP-1D2DD655`）：源站立点 `101,64,100` 到目标站立点 `103,64,100`，中间有 `102,64,100` 木桶阻挡，A* 自动绕行完成，任务状态同样为 `completed`。服务端 NBT 检查结果：

```text
100,64,100 Items: [{count: 32, Slot: 0b, id: "minecraft:stone"}]  // 第一次取货前64，取出32
102,64,100 Items: [{count: 32, Slot: 0b, id: "minecraft:stone"}]  // 第一次收到32
```

任务完成后 `list` 显示 0 个玩家，假人已自动清理。`Pathfinder` 在源/目标均为同一 Y 平面时完成路径搜索；如站立高度不同会返回错误，不会上下方块。


## 2026-11-28 真实服务端复验：扫描 → 库存 → 下单 → 假人取货闭环

环境：Minecraft `1.21.11` + Fabric Loader `0.20.1` + Fabric API `0.141.6+1.21.11` + Carpet `1.4.194+v251223` + Java 25，Windows 本机 `gradlew runServer`。

### 构建

```text
> Task :build
BUILD SUCCESSFUL in 25m28s
build/libs/senyu-logistics-fabric-1.0.0.jar  50,233 B
```

### 区域扫描

超平坦世界（`level-type=minecraft:flat`）在 `(0,-60,0)` 放木桶，装入 `stone×64` 与 `diamond×8`（混装）：

```text
[senyu-logistics/scanner] 通道 channel-1 扫描完成：1 个容器，1 个混装容器，2 条物品记录
[senyu-logistics-upload] 通道 channel-1 上传成功：HTTP 200
{"acceptedContainers":1,"acceptedRecords":2,"mixedContainers":1}
```

后台 `/api/admin/alerts` 生成 `container_mixed_items`：`通道 channel-1 的容器 (0,-60,0) 检测到不同物品：stone×64、diamond×8，请检查该容器。`

### 本次发现并修复的问题

`POST /api/game/container-scan` 原先只写通道容器与告警表，不写 `inventory_stock`，导致扫描到的木桶永远因「库存不足」无法被审批下发。修复后扫描会按「容器 + 物品」同步库存（`available = reported - frozen - discrepancy`），并在 `reported < frozen + discrepancy` 时写 `reported_below_frozen` 告警。修复后 `/api/admin/storage` 出现 `(0,-60,0) barrel stone 64 / diamond 8`。

### 假人取货配送

申请 `APP-E6EF5092`：`stone × 16`，源 `(0,-60,0)` 木桶 → 目标 `(6,-60,0)` 木桶；管理员审批后自动下发（`dispatched`）。服务端日志：

```text
[21:52:49] mcseoEDEF0C joined the game
[21:52:50] 假人 mcseoEDEF0C 已创建，开始前往木桶
[21:52:50] 假人 mcseoEDEF0C 从 BlockPos{x=0, y=-60, z=0} 取货 stone × 16
[21:52:50] 寻路（仅水平，不上下方块）：BlockPos{x=1, y=-60, z=0} -> BlockPos{x=5, y=-60, z=0}，5 个节点
[21:52:50] 假人 mcseoEDEF0C 在 BlockPos{x=6, y=-60, z=0} 卸货完成
```

服务端 NBT 校验：

```text
data get block 6 -60 0 Items -> [{count: 16, Slot: 0b, id: "minecraft:stone"}]
data get block 0 -60 0 Items -> [{count: 48, Slot: 0b, id: "minecraft:stone"}, {count: 8, Slot: 5b, id: "minecraft:diamond"}]
```

后台校验：

- 申请状态 `completed`；
- `/api/admin/storage`：源桶 stone `reported 48 / available 48`，目标桶 stone `reported 16 / available 16`，`frozen` 全部归零；
- `/api/admin/queue`：`{"byStatus":{"delivered":4},"byType":{"transport":4},"total":4,"deadLetters":0,"queued":0}`；
- 下一轮自动扫描（60s）回报 `2 个容器，1 个混装容器，3 条物品记录`，说明目标桶新物品也被纳入库存。

### 注意事项

- **`pause-when-empty-seconds=0`**：1.21 服务端在无人时自动暂停 tick（日志 `Server empty for 60 seconds, pausing`），暂停后 Mod 不再轮询假人任务，申请会停在「已下发」不动。必须把该值设为 `0`。
- 该服务端 `run/` 目录是本地联调用的一次性产物，交付仓库中不包含世界存档。