# mcseo全物品物流系统 · Minecraft 在线物品物流预定系统

一个可运行的 Minecraft 物品物流预定系统演示：申请人提交物流申请，管理员审批，系统持久化预扣库存并通过消息队列下发给 Bot。游戏服端使用 **Fabric 服务端 Mod** 直接读取实时世界中的木桶容器并按配置区域上传数据，管理后台展示队列、库存、回收、通道扫描与审计信息。

## 快速启动（Windows 本地演示）

前置：.NET 10 SDK。当前电脑已安装。

```powershell
git clone https://github.com/OCE-MTXF/mcseo-logistics.git
cd mcseo-logistics
powershell -ExecutionPolicy Bypass -File .\启动系统.ps1
```

打开：

- 申请人端：http://127.0.0.1:8787/
- 管理后台：http://127.0.0.1:8787/admin
- 管理员：`admin` / `Admin@123456`
- 游戏服 key：`demo-game-key-2026`
- Bot token：`demo-bot-token-2026`

停止：

```powershell
powershell -ExecutionPolicy Bypass -File .\停止系统.ps1
```

说明：启动脚本会启动独立的 QueueBroker（端口 8788）、API（8787）和 Bot 模拟器。QueueBroker 使用独立 SQLite WAL 文件，重启后消息不丢失。Fabric 服务端 Mod 安装到游戏服务器后独立运行。

## 验收与演示

```powershell
powershell -ExecutionPolicy Bypass -File .\运行端到端演示.ps1
```

包含 7 个场景：

1. 申请 → 审批 → 下发冻结 → Bot 完成 → 核销 → 后台展示；
2. 执行中修改目标与数量 → 变更审批 → Bot 确认 → 继续执行；
3. 执行中终止 → Bot 上报搬出物品 → 生成回收任务 → 按实际数量回滚 → 差额挂账；
4. Bot 执行失败 → 冻结回滚；
5. Fabric 区域扫描上传 → 混装容器告警；
6. 开放 API 查询木桶坐标与内部物品；
7. 区域扫描到的木桶自动进入可下发库存 → 审批直接下发 → Bot 完成核销。

单元测试：

```powershell
dotnet test LogisticsSystem.slnx -c Release
```

界面自动化测试（真实浏览器，需系统已启动）：

```powershell
powershell -ExecutionPolicy Bypass -File .\运行界面测试.ps1
```

该脚本用无头 Edge + CDP 打开申请人端与管理后台，走完「浏览全物品 → 选物品下单 → 后台登录审批 → 自动下发 → 假人完成核销」，并额外验证库存不足时的审批提示，共 18 条断言，关键节点截图写入 `artifacts\shots`。实现见 [tools/ui-smoke.mjs](tools/ui-smoke.mjs)。

当前验证结果：`Logistics.Tests 17/17`、`Logistics.E2E 7/7`（新增场景 7：扫描结果直接进库存并可下单）、界面冒烟 `18/18`，Fabric Mod `gradlew build` 通过。

真实 Fabric 服务端（Minecraft 1.21.11 + Fabric Loader 0.20.1 + Carpet 1.4.194）复验通过：`/senyu scan channel-1` 扫描到 `(0,-60,0)` 木桶（stone×64、diamond×8，混装告警），扫描结果自动写入 `inventory_stock`；随后在申请人端下单 16 个石头（源 `(0,-60,0)` → 目标 `(6,-60,0)` 木桶），管理员审批后自动下发，假人 `mcseoEDEF0C` 出生并寻路取货、卸货，服务端 NBT 校验 `(6,-60,0)` 已收到 `16` 个石头、源桶剩 `48` 个石头，后台申请状态 `completed`，库存 `available` 同步为 48/16。

## Fabric 服务端 Mod（替代 Windows exe）

目标：Minecraft `1.21.11` + Fabric Loader `0.20.1` + Fabric API `0.141.6+1.21.11`。

```powershell
cd 游戏服务器解析/fabric-mod
.\gradlew.bat build
```

产物：

```text
build/libs/senyu-logistics-fabric-1.0.0.jar
```

已构建的发布副本见 [Releases v1.0.0](https://github.com/OCE-MTXF/mcseo-logistics/releases/tag/v1.0.0) 中的 `Logistics-FabricMod-1.0.0.zip`（含本 Mod jar、Carpet 1.4.194 兼容 jar、配置示例、README、验证记录）；也可用上一节命令从源码构建。

安装到 Fabric 服务端 `mods/` 后，首次启动生成 `config/senyu-logistics.json`。通过该配置：

- 配置 3 个全物品通道，每个通道可写任意多组 `[x,y,z]` 到 `[x,y,z]` 的闭合长方体区域；
- 只扫描指定容器（默认 `minecraft:barrel` 木桶）；
- 自动汇总容器内每种物品的 `itemId` 和数量；
- 同一容器出现多种物品时写入 `hasDifferentItems: true`，后端自动生成该坐标的 `container_mixed_items` 告警；
- `botEnabled=true` 时轮询云后端 Bot 任务，使用 Carpet 假人执行“木桶取货 → 指定容器卸货”，并回传 `completed/failed`。

假人功能需要额外安装 Carpet Mod（验证版本 `1.4.194`，Minecraft `1.21.11`）；从 Modrinth 或 Releases 包内获取。假人寻路为自研 A*，固定 Y 平面、四方向、不跳跃、不上下方块；源/目标站立高度不同会直接报错。

命令：`/senyu scan`、`/senyu scan channel-1`、`/senyu status`、`/senyu reload`。

### 在真实服务端联调（本地复现步骤）

1. 把 `senyu-logistics-fabric-1.0.0.jar` 与 Releases 包内的 `fabric-carpet-1.21.11-1.4.194.jar` 一起放入服务端 `mods/`；
2. `server.properties` 建议：`online-mode=false`、`enable-rcon=true`、`rcon.port=25575`、`rcon.password=logistics123`、`spawn-protection=0`、`max-tick-time=-1`，**并设置 `pause-when-empty-seconds=0`** —— 1.21 服务端无人时会自动暂停 tick，暂停后 Mod 不再轮询假人任务，申请会停在「已下发」；
3. `run\config\senyu-logistics.json` 填 `apiBaseUrl`（本机为 `http://127.0.0.1:8787`）、`gameKey`、`botToken`、`fakePlayerSpawn` 与扫描区域（`containerTypes` 用 `minecraft:barrel`）；
4. 启动服务端后可用 `node tools/rcon.mjs "命令"` 快速造景与验证，例如：

```powershell
node tools/rcon.mjs "setworldspawn 0 -60 0" "forceload add -32 -32 32 32" `
  "setblock 0 -60 0 minecraft:barrel" "setblock 6 -60 0 minecraft:barrel" `
  "item replace block 0 -60 0 container.0 with minecraft:stone 64" "senyu scan channel-1"
```

5. 扫描后后台 `/api/admin/storage` 即可看到该木桶的可下发库存，随后在申请人端下单、管理员审批即可由假人完成取货配送。
完整配置、上传 JSON、假人任务和寻路说明见 [游戏服务器解析/fabric-mod/README.md](游戏服务器解析/fabric-mod/README.md)。

## 开放 API

新增只读开放接口，供外部系统查询木桶坐标和内部物品：

```text
GET /api/open/v1/barrels
GET /api/open/v1/barrels/{serverId}/{x}/{y}/{z}
GET /api/open/v1/channels
GET /api/open/v1/summary
```

支持 `serverId`、`channelId`、`dimension`、`containerType`、`includeItems`、`limit`、`offset` 查询参数。生产环境可设置 `OPEN_API_KEY`，通过 `X-Open-Api-Key` 请求头保护接口。

完整说明：[网页后端/docs/OPEN_API.md](网页后端/docs/OPEN_API.md)

## Linux 服务端部署

发布 Linux 自包含包：

```bash
cd 网页后端/deploy/linux
./publish.sh
```

上传发布包 `mc-logistics-linux.tar.gz`（从 [Releases](https://github.com/OCE-MTXF/mcseo-logistics/releases/tag/v1.0.0) 下载，或在本地运行上面的 publish.sh 生成，产物默认位于仓库根的 `artifacts/`）到 Linux 服务器，执行：

```bash
mkdir -p /tmp/mc-logistics
tar -xzf /tmp/mc-logistics-linux.tar.gz -C /tmp/mc-logistics
cd /tmp/mc-logistics
ADMIN_PASSWORD='请替换' bash install.sh
```

也可以在当前 Windows 电脑运行 `部署到服务器.ps1`，交互输入 SSH 地址/密码，脚本会自动上传并安装（含 fail2ban）。

安装脚本会安装 `fail2ban`、Nginx，并注册 systemd 服务。详细步骤见 [网页后端/docs/DEPLOYMENT.md](网页后端/docs/DEPLOYMENT.md)。

远程部署：`部署到服务器.ps1` 通过 SSH 上传并安装；目标主机用 `-ServerHost` 传入，仓库内默认值是占位地址 `your-server.example.com`，使用前请替换为自己的服务器。

## 发布包（GitHub Releases）

二进制与自包含部署包不进入 Git 仓库（体积大、可重建），统一放在 [Releases v1.0.0](https://github.com/OCE-MTXF/mcseo-logistics/releases/tag/v1.0.0)：

| 文件 | 说明 |
| --- | --- |
| `Logistics-FabricMod-1.0.0.zip` | Fabric 服务端 Mod + Carpet 1.4.194 + 配置示例 + 验证记录 |
| `mc-logistics-linux.tar.gz` | Linux x64 自包含发布包（api / queue / bot-simulator / 前端静态资源 / systemd / Nginx / install.sh） |
| `SHA256SUMS.txt` | 以上文件的 SHA256 校验和 |

源码克隆后可直接构建：后端 `dotnet build LogisticsSystem.slnx -c Release`，Mod 见上文「Fabric 服务端 Mod」。

## 目录结构

```text
mcseo-logistics/                （仓库根目录，即本工程原名「物流系统」）
  物流系统.slnx / global.json / Directory.Build.props
  启动系统.ps1 / 停止系统.ps1 / 运行端到端演示.ps1 / 运行界面测试.ps1
  tools/ui-smoke.mjs             无头浏览器 + CDP 界面冒烟测试
  tools/rcon.mjs                 RCON 客户端，用于真实服务端造景与验证
  网页后端/
    src/Logistics.Contracts       共享 DTO / 状态常量
    src/Logistics.Api            ASP.NET Core API + SQLite + SSE
    src/Logistics.QueueBroker    持久化消息队列服务
    src/Logistics.BotSimulator   Bot 协议模拟器
    tools/ItemCatalogBuilder     Wiki 物品 ID 抓取与过滤工具
    tests/Logistics.Tests        xUnit 后端测试
    tests/Logistics.E2E          七个业务场景端到端演示
    db/schema.sql, db/queue-schema.sql
    data/items.sample.json       1673 条物品（1558 可获取，115 被过滤）
    data/item-rules.json         过滤规则
    docs/API.md, docs/DEPLOYMENT.md
    deploy/linux/                Linux 发布、systemd、Nginx、远程部署脚本
  网页前端/public/               原生 HTML/CSS/JS 申请人端与管理后台
  网页前端/public/assets/item-icons/  1673 个物品图标
  游戏服务器解析/
    fabric-mod/                  Fabric 服务端 Mod 源码、Gradle Wrapper、配置示例
      src/main/java/com/senyu/logistics/
      src/main/resources/fabric.mod.json
      config.example.json
      README.md
    README.md
    fabric-mod/VERIFICATION.md  真实服务端验证记录
```

## 关键设计

- **过滤**：官方 Java 版物品 ID 页为主源，并合并其声明的方块 ID 关联表；剔除仅创造/命令/结构/刷怪蛋/已移除等条目，`end_portal_frame` 保留。结果写入 `items`，管理员可白名单/黑名单复核。
- **库存**：SQLite `BEGIN IMMEDIATE` + 条件更新，`available/frozen/discrepancy` 三桶；冻结/核销/释放/回收均有唯一幂等键；后台维护器处理 Bot 确认超时与任务超时回滚。
- **消息队列**：独立进程 + 独立 SQLite WAL，支持发布去重、租约、重试、死信、重投、优先级、按容器分区。
- **安全**：管理员 HttpOnly 会话 + CSRF；Bot Bearer token；游戏服 HMAC 签名 + 时间窗 + nonce 防重放；敏感配置走环境变量。
- **游戏服**：Fabric 服务端 Mod 在服务器线程遍历配置区域，读取实时木桶容器；每个物品 ID 一条汇总记录，混装容器写入 `hasDifferentItems=true` 并由云后端生成告警。
- **扫描即库存**：`/api/game/container-scan` 在写入通道容器记录的同时，按「容器 + 物品」汇总写入 `inventory_stock`（`available = reported - frozen - discrepancy`），真实服务端扫描到的木桶可直接被审批下发，无需再依赖旧的 `storage/upload`。若 `reported < frozen + discrepancy` 会写 `reported_below_frozen` 告警，避免储量覆盖已冻结/挂账数量。
- **审批即下发**：管理员通过申请后系统立即尝试自动下发（冻结库存 → 投递运输任务）。若源容器可用库存不足，申请保持 `approved` 不静默失败，后台会弹出黄色提示引导管理员补货后手动「下发」或「强终」。

## 已知边界

- `Logistics.BotSimulator` 仍保留用于协议演示；真实 Fabric 服务端搬运使用 `FakePlayerTaskRunner` + Carpet 假人，实测已完成后端任务闭环。
- Fabric Mod 目标版本为 Minecraft `1.21.11`，切换到其他 Minecraft 版本时需要调整 `gradle.properties` 并重新编译。
- SQLite + 单 API 实例适合单服/中小规模 demo；大规模多节点可替换 PostgreSQL 与 RabbitMQ，接口契约已隔离。
- 远程部署要求目标服务器的 22/80/443 可达；仓库中不含任何真实服务器地址与凭据，请自行通过 `-ServerHost` / `-AdminPassword` 传入。

## 文档

- [API 文档](网页后端/docs/API.md)
- [部署说明（Linux + Fabric Mod）](网页后端/docs/DEPLOYMENT.md)
- [Fabric 服务端 Mod 说明](游戏服务器解析/fabric-mod/README.md)
