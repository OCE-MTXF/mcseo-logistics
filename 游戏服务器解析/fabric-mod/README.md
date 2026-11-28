# mcseo全物品物流系统 Fabric 服务端 Mod

这是 `游戏服务器解析` 的新游戏服组件，替代原来的 Windows 独立 exe。它以 Fabric 服务端 mod 的形式运行在 Minecraft 服务器 JVM 内，直接读取实时世界中的木桶容器，不再依赖投影文件或 Windows 程序。

## 1. 构建

前置：Java 21+（Gradle 构建插件当前需要 Java 25），Gradle 9.8.2。项目自带 Gradle Wrapper。

```powershell
cd 游戏服务器解析/fabric-mod
.\gradlew.bat build
```

Linux/macOS：

```bash
cd 游戏服务器解析/fabric-mod
chmod +x gradlew
./gradlew build
```

产物：

```text
build/libs/senyu-logistics-fabric-1.0.0.jar
```

复制到 Fabric 服务端 `mods/` 目录，同时安装对应版本的 Fabric API（配置见 `gradle.properties`，当前目标：Minecraft `1.21.11`，Fabric Loader `0.20.1`，Fabric API `0.141.6+1.21.11`）。

## 2. 配置

首次启动服务器会生成：

```text
config/senyu-logistics.json
```

可直接用 `config.example.json` 覆盖后修改。核心结构：

```json
{
  "serverId": "demo-server",
  "serverKey": "demo-game-key-2026",
  "apiBaseUrl": "http://127.0.0.1:8787",
  "autoScan": true,
  "scanOnStartup": true,
  "scanIntervalSeconds": 60,
  "botEnabled": true,
  "botToken": "demo-bot-token-2026",
  "botPollIntervalSeconds": 2,
  "fakePlayerNamePrefix": "mcseo",
  "fakePlayerSpawn": null,
  "maxPathNodes": 50000,
  "channels": [
    {
      "channelId": "channel-1",
      "enabled": true,
      "dimension": "minecraft:overworld",
      "containerTypes": ["minecraft:barrel"],
      "regions": [
        { "name": "区域 1", "enabled": true, "from": [0, 0, 0], "to": [50, 10, 10] },
        { "name": "区域 2（预留）", "enabled": false, "from": [0, 0, 0], "to": [0, 0, 0] },
        { "name": "区域 3（预留）", "enabled": false, "from": [0, 0, 0], "to": [0, 0, 0] }
      ]
    }
  ]
}
```

规则：

- 通道数不限，默认预留 `channel-1`、`channel-2`、`channel-3` 三个全物品通道。
- 每个通道的 `regions` 可填写任意多组区域；每组的 `from` 和 `to` 是闭合长方体的两个对角坐标，例如 `[0,0,0]` 到 `[50,10,10]` 会扫描 51×11×11 的所有方块。
- `enabled=false` 的区域不扫描，用来预留坐标槽。
- `containerTypes` 按方块 ID 过滤，默认只扫描 `minecraft:barrel`；如需箱子可加 `minecraft:chest`。
- `serverKey` 必须是后台为该服务器签发的 key，不能写进前端。
- `apiBaseUrl` 指向云后端根地址，例如 `http://your-server.example.com`。
- `botEnabled=true` 时启用 Carpet 假人任务执行器；需要同时安装 Carpet Mod。
- `botToken` 是后台为服务器签发的 Bot Token，不是游戏服 HMAC key。
- `fakePlayerSpawn` 为假人初始出生点 `[x,y,z]`；不填时从木桶旁边的可站立点出生。
- `maxPathNodes` 是单次 A* 搜索的节点上限，默认 50000，用于防止错误坐标拖慢服务器。

修改后执行：

```text
/senyu reload
```

手动扫描：

```text
/senyu scan
/senyu scan channel-1
/senyu status
```

## 3. 上传格式

每个容器中每种物品一条记录，汇总后上传：

```json
{
  "serverId": "demo-server",
  "scanId": "a1b2c3...",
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

`hasDifferentItems` 在该容器内出现超过一种物品 ID 时为 `true`。后端按 `containerPos` 聚合，并写入 `container_mixed_items` 告警；同一容器重复扫描不会重复堆积未确认告警。

## 4. Carpet 假人调度

### 安装

同时安装 Carpet Mod（当前验证版本 `Carpet 1.4.194 for Minecraft 1.21.11`），并确保服务器允许 `/player` 命令。Fabric API 和本 Mod 继续安装在 `mods/`。

### 必须关闭「服务器空闲暂停」

Minecraft 1.21 起服务端在没有玩家时会自动暂停 tick（日志 `Server empty for 60 seconds, pausing`）。暂停后本 Mod 不再轮询假人任务，后端申请会停在「已下发」不动。请在 `server.properties` 设置：

```properties
pause-when-empty-seconds=0
```


### 任务来源

Mod 以 `botToken` 调用云后端：

```text
GET /api/bot/tasks/next
POST /api/bot/tasks/{taskId}/status
```

任务类型为 `transport` 时执行：

1. 根据任务 `source` 找到木桶，并找到与木桶同层的可站立点；
2. 通过 Carpet 生成假人，按 A* 路径移动到木桶旁；
3. 从木桶取出指定 `itemId` 和 `quantity`，放入假人背包；
4. 以同一平面继续寻路到 `target`；目标方块是容器时放入容器，不是容器时在目标区域卸货（掉落）；
5. 回传 `completed`；
6. 目标空间不足、源物品不足、路径不可达时回传 `failed` 和原因。

### 自研寻路

`Pathfinder.java` 是独立实现的 A*：

- 只在固定 Y 平面搜索；
- 只允许上下左右四个方向，不使用斜线、跳跃、楼梯、梯子、水域或方块破坏；
- 每个节点要求脚部和头部无碰撞、下方有可站立方块；
- 使用 `HashMap` + `PriorityQueue`，默认最多 50000 个节点；
- 如果源/目标容器站立高度不同，直接返回明确失败，不会偷偷上下方块。

### 配置示例

```json
{
  "botEnabled": true,
  "botToken": "demo-bot-token-2026",
  "botPollIntervalSeconds": 2,
  "fakePlayerNamePrefix": "mcseo",
  "fakePlayerSpawn": [97, 64, 100],
  "maxPathNodes": 50000
}
```

`fakePlayerSpawn` 建议设置在实际仓库通道的地面位置；不设置时假人从木桶旁边的可站立点出生。

## 5. 测试说明

本地实际启动 Fabric 1.21.11 服务端、放置混装木桶并执行 `/senyu scan channel-1` 的记录见 [VERIFICATION.md](VERIFICATION.md)。Carpet 假人取货/卸货的实测记录也记录在该文件中。

- 用 `/senyu status` 检查通道和区域配置。
- 用 `/senyu scan channel-1` 在同区域放置不同物品的木桶，检查云后台告警。
- 区域扫描会在服务端线程执行；`maxVolume` 用于限制单区域体积，避免误填超大坐标造成卡顿。
- 该 mod 是服务端环境（`"environment": "server"`），不需要客户端安装。
- 区域扫描上报后，云后端会把容器内每种物品汇总写入 `inventory_stock`（`available = reported - frozen - discrepancy`），因此扫描到的木桶可以直接被下单与审批下发，不需要再调用 `POST /api/game/storage/upload`。
- 可用 `GET /api/open/v1/barrels`、`GET /api/admin/storage` 核对扫描结果是否已进入库存。
