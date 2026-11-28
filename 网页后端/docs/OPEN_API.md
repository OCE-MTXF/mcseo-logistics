# 开放 API

面向外部程序的只读查询接口。所有响应为 UTF-8 JSON。

默认地址：`http://127.0.0.1:8787`

如果需要保护开放接口，在启动 API 时设置环境变量：

```powershell
$env:OPEN_API_KEY='your-open-api-key'
```

设置后所有 `/api/open/v1/*` 请求必须携带：

```http
X-Open-Api-Key: your-open-api-key
```

未设置 `OPEN_API_KEY` 时，开放 API 默认不校验 key。

## 1. 获取木桶列表及内部物品

```http
GET /api/open/v1/barrels
```

可选查询参数：

| 参数 | 说明 |
| --- | --- |
| `serverId` | 服务器 ID，例如 `demo-server` |
| `channelId` | 通道 ID，例如 `channel-1` |
| `dimension` | 维度，例如 `minecraft:overworld` |
| `containerType` | 容器类型，例如 `barrel` |
| `includeItems` | 是否返回 `items`，默认 `true` |
| `limit` | 返回条数，1~500，默认 100 |
| `offset` | 偏移量，默认 0 |

示例：

```http
GET /api/open/v1/barrels?serverId=demo-server&channelId=channel-1&includeItems=true
```

响应：

```json
{
  "total": 2,
  "limit": 100,
  "offset": 0,
  "barrels": [
    {
      "serverId": "demo-server",
      "channelId": "channel-1",
      "dimension": "minecraft:overworld",
      "x": 10,
      "y": 64,
      "z": 10,
      "containerType": "barrel",
      "itemKinds": 2,
      "totalQuantity": 76,
      "hasDifferentItems": true,
      "lastScanId": "a1b2c3d4e5f6",
      "updatedAt": "2026-11-14T01:00:00.000Z",
      "items": [
        { "itemId": "dirt", "quantity": 12, "hasDifferentItems": true },
        { "itemId": "stone", "quantity": 64, "hasDifferentItems": true }
      ]
    }
  ]
}
```

## 2. 获取单个木桶详情

```http
GET /api/open/v1/barrels/{serverId}/{x}/{y}/{z}?channelId=channel-1&dimension=minecraft:overworld
```

维度不填时返回该坐标最近更新的一个通道木桶。

响应与列表中的单个 `barrels[]` 对象相同。

## 3. 获取通道汇总

```http
GET /api/open/v1/channels
```

返回每个服务器/通道/维度的木桶数量、物品种类数、总数量、混装数量及最后更新时间。

## 4. 获取总体汇总

```http
GET /api/open/v1/summary
```

示例响应：

```json
{
  "barrelCount": 12,
  "mixedBarrelCount": 2,
  "itemQuantity": 2048
}
```

## curl 示例

```bash
curl "http://127.0.0.1:8787/api/open/v1/barrels?channelId=channel-1"
curl "http://127.0.0.1:8787/api/open/v1/barrels/demo-server/10/64/10?channelId=channel-1&dimension=minecraft:overworld"
curl "http://127.0.0.1:8787/api/open/v1/channels"
curl "http://127.0.0.1:8787/api/open/v1/summary"
```

如果启用了 `OPEN_API_KEY`：

```bash
curl -H "X-Open-Api-Key: your-open-api-key" "http://127.0.0.1:8787/api/open/v1/barrels"
```
