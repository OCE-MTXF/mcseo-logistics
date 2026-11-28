# 游戏服务器解析 — Fabric 服务端 Mod

原 Windows 独立代理已移除，游戏服端改为 Fabric 服务端 Mod：

- 运行位置：Minecraft Fabric 服务端 JVM 内，无需 Windows 程序。
- 目标版本：Minecraft `1.21.11`，Fabric Loader `0.20.1`，Fabric API `0.141.6+1.21.11`。
- 配置文件：服务器 `config/senyu-logistics.json`。
- 功能：按通道配置任意多组 `from`/`to` 三维坐标长方体区域，扫描区域内指定容器（默认木桶），上传通道 ID、容器坐标、容器内物品 ID、数量、是否存在不同物品。
- 混装容器：后端生成 `container_mixed_items` 告警。
- 命令：`/senyu scan`、`/senyu scan <channelId>`、`/senyu status`、`/senyu reload`。

## 构建

```powershell
cd 游戏服务器解析/fabric-mod
.\gradlew.bat build
```

产物：`build/libs/senyu-logistics-fabric-1.0.0.jar`

## 快速文件

- [Fabric Mod 源码](fabric-mod/src/main/java/com/senyu/logistics)
- [配置示例](fabric-mod/config.example.json)
- [完整使用文档](fabric-mod/README.md)
- [fabric.mod.json](fabric-mod/src/main/resources/fabric.mod.json)

## 配置结构

```json
{
  "serverId": "demo-server",
  "serverKey": "demo-game-key-2026",
  "apiBaseUrl": "http://127.0.0.1:8787",
  "autoScan": true,
  "scanIntervalSeconds": 60,
  "channels": [
    {
      "channelId": "channel-1",
      "enabled": true,
      "dimension": "minecraft:overworld",
      "containerTypes": ["minecraft:barrel"],
      "regions": [
        { "name": "区域 1", "enabled": true, "from": [0, 0, 0], "to": [50, 10, 10] },
        { "name": "区域 2（预留）", "enabled": false, "from": [0, 0, 0], "to": [0, 0, 0] }
      ]
    }
  ]
}
```

`from`/`to` 是闭合长方体两个对角，扫描包含边界。`enabled=false` 的区域可用来预留多组坐标槽。`containerTypes` 可配置 `minecraft:barrel`、`minecraft:chest` 等容器方块。

## 上传 JSON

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

同一容器出现超过一种物品 ID 时，该容器所有记录都带 `hasDifferentItems: true`；云后端按容器坐标聚合并写入混装告警。
