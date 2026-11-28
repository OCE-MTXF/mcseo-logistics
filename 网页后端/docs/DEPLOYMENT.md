# 部署说明

## 1. Linux 服务端（推荐 Ubuntu 22.04/24.04 Debian 12）

### 构建发布包

在 Windows 或 Linux 开发机执行：

```bash
cd 网页后端/deploy/linux
chmod +x publish.sh install.sh
./publish.sh
```

生成：

- `artifacts/linux/api`：ASP.NET Core API（linux-x64，自包含）
- `artifacts/linux/queue`：消息队列服务（linux-x64，自包含）
- `artifacts/linux/bot-simulator`
- `artifacts/mc-logistics-linux.tar.gz`：含安装脚本和 systemd 配置的部署包

### 上传并安装

```bash
scp artifacts/mc-logistics-linux.tar.gz root@SERVER:/tmp/
ssh root@SERVER
mkdir -p /tmp/mc-logistics && tar -xzf /tmp/mc-logistics-linux.tar.gz -C /tmp/mc-logistics
cd /tmp/mc-logistics
ADMIN_PASSWORD='请替换为强密码' APP_PORT=8787 bash install.sh
```

如果开发机有 Python 与 paramiko，也可以一条命令自动上传并安装（需要 SSH 密码）：

```bash
python -m pip install paramiko
python 网页后端/deploy/linux/deploy_remote.py \
  --host your-server.example.com --user root --password '<SSH密码>' \
  --archive artifacts/mc-logistics-linux.tar.gz \
  --admin-password '请替换为强密码'
```

安装脚本会自动：

- 安装 `fail2ban`、`nginx` 等依赖。
- 创建 `mclogistics` 系统用户、`/opt/mc-logistics` 程序目录和 `/var/lib/mc-logistics` 数据目录。
- 写入受保护的 `/etc/mc-logistics/api.env`、`queue.env`。
- 注册并启动 `logistics-api.service`、`logistics-queue.service`。
- 配置 Nginx 反向代理（80 端口）；SSE 已关闭 proxy buffering。
- 启动 fail2ban 的 sshd 防护。

访问：

- 申请人端：`http://服务器IP/`
- 管理后台：`http://服务器IP/admin`
- 健康检查：`http://服务器IP/api/health`

### 环境变量

| 变量 | 默认值 | 说明 |
| --- | --- | --- |
| `APP_PORT` | `8787` | API 监听端口 |
| `APP_DB_PATH` | `/var/lib/mc-logistics/data/app.db` | 应用数据库 |
| `QUEUE_PORT` | `8788` | 队列服务端口（仅本机） |
| `QUEUE_DB_PATH` | `/var/lib/mc-logistics/data/queue.db` | 队列数据库 |
| `ADMIN_USERNAME` | `admin` | 初始管理员 |
| `ADMIN_PASSWORD` | `Admin@123456` | 初始密码，生产必须修改 |
| `GAME_SERVER_KEY` | `demo-game-key-2026` | 演示游戏服 HMAC key |
| `BOT_TOKEN` | `demo-bot-token-2026` | 演示 Bot token |
| `OPEN_API_KEY` | 空（不校验） | 开放 API 的 `X-Open-Api-Key`，生产建议设置 |
| `QUEUE_INTERNAL_TOKEN` | 安装时随机生成 | API → QueueBroker 内部 token |
| `CHANGE_ACK_TIMEOUT_SECONDS` | `30` | Bot 目标确认超时 |
| `TASK_TIMEOUT_MINUTES` | `15` | Bot 任务超时回收时间 |

### 服务管理

```bash
systemctl status logistics-api logistics-queue
journalctl -u logistics-api -f
systemctl restart logistics-api
fail2ban-client status sshd
```

数据备份：备份 `/var/lib/mc-logistics/data/app.db` 与 `queue.db`，或定期执行 SQLite 在线备份。

## 2. Fabric 服务端 Mod

原 Windows 独立代理已移除。游戏服端改为 Fabric 服务端 Mod，直接读取 Minecraft 实时世界中的木桶容器。

目标版本：Minecraft `1.21.11`，Fabric Loader `0.20.1`，Fabric API `0.141.6+1.21.11`。

### 构建

```bash
cd 游戏服务器解析/fabric-mod
./gradlew build
```

产物：`build/libs/senyu-logistics-fabric-1.0.0.jar`

### 安装

1. 将 jar 放入 Fabric 服务端 `mods/`。
2. 安装对应版本的 Fabric API。
3. 启动一次服务器，生成 `config/senyu-logistics.json`。
4. 参照 `config.example.json` 配置 3 个通道和任意多组 `from`/`to` 坐标区域。
5. 执行 `/senyu reload`，再执行 `/senyu scan`。

### 常用命令

```text
/senyu scan
/senyu scan channel-1
/senyu status
/senyu reload
```

### 常见问题

- **401/403**：检查 `serverKey`、服务器系统时间是否同步。
- **没有扫描到容器**：检查 `containerTypes` 是否包含目标方块 ID（默认 `minecraft:barrel`），以及区域坐标是否正确。
- **区域过大**：调整 `maxVolume`，避免一次扫描过大的长方体。
- **混装告警**：同一容器不同物品 ID 超过一种时，mod 上传 `hasDifferentItems=true`，后端生成 `container_mixed_items` 告警。

## 3. fail2ban

安装脚本自动启用 SSH 防护：

```bash
apt-get install -y fail2ban
systemctl enable --now fail2ban
fail2ban-client status sshd
```

日志默认写入 `/var/log/fail2ban.log`。如需调整阈值，修改 `/etc/fail2ban/jail.d/mc-logistics.local` 后：

```bash
fail2ban-client reload
```
