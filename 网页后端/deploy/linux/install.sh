#!/usr/bin/env bash
set -euo pipefail

# Minecraft Logistics demo installer for Debian/Ubuntu Linux.
# Usage: sudo ADMIN_PASSWORD='Admin@123456' ./install.sh [publish-dir]

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SOURCE="${1:-$SCRIPT_DIR}"
APP_DIR=/opt/mc-logistics
DATA_DIR=/var/lib/mc-logistics
CONF_DIR=/etc/mc-logistics
SERVICE_USER=mclogistics
APP_PORT="${APP_PORT:-8787}"
QUEUE_PORT="${QUEUE_PORT:-8788}"
ADMIN_USER="${ADMIN_USER:-admin}"
ADMIN_PASSWORD="${ADMIN_PASSWORD:-Admin@123456}"
BOT_TOKEN="${BOT_TOKEN:-demo-bot-token-2026}"
GAME_SERVER_KEY="${GAME_SERVER_KEY:-demo-game-key-2026}"
QUEUE_INTERNAL_TOKEN="${QUEUE_INTERNAL_TOKEN:-$(head -c 48 /dev/urandom | base64 | tr -d '\n')}"

if [[ $EUID -ne 0 ]]; then echo "please run as root" >&2; exit 1; fi
if [[ ! -f "$SOURCE/api/Logistics.Api" ]]; then echo "publish dir not found: $SOURCE" >&2; exit 1; fi
chmod +x "$SOURCE/api/Logistics.Api" "$SOURCE/queue/Logistics.QueueBroker" 2>/dev/null || true

export DEBIAN_FRONTEND=noninteractive
apt-get update -y
apt-get install -y --no-install-recommends fail2ban nginx ca-certificates curl unzip

if ! id "$SERVICE_USER" >/dev/null 2>&1; then
  useradd --system --home "$DATA_DIR" --shell /usr/sbin/nologin "$SERVICE_USER"
fi
install -d -m 0755 -o "$SERVICE_USER" -g "$SERVICE_USER" "$APP_DIR" "$DATA_DIR" "$DATA_DIR/data"
install -d -m 0750 -o root -g "$SERVICE_USER" "$CONF_DIR"

systemctl stop logistics-api.service logistics-queue.service 2>/dev/null || true
rm -rf "$APP_DIR/api" "$APP_DIR/queue" "$APP_DIR/bot-simulator"
cp -R "$SOURCE/api" "$APP_DIR/api"
cp -R "$SOURCE/queue" "$APP_DIR/queue"
if [[ -d "$SOURCE/bot-simulator" ]]; then cp -R "$SOURCE/bot-simulator" "$APP_DIR/bot-simulator"; fi
chown -R "$SERVICE_USER:$SERVICE_USER" "$APP_DIR"
chmod 0755 "$APP_DIR/api/Logistics.Api" "$APP_DIR/queue/Logistics.QueueBroker" "$APP_DIR/bot-simulator/Logistics.BotSimulator" 2>/dev/null || true
chmod -R u+rwX,go-rwx "$DATA_DIR"

cat > "$CONF_DIR/api.env" <<EOF
ASPNETCORE_ENVIRONMENT=Production
ASPNETCORE_URLS=http://0.0.0.0:${APP_PORT}
APP_PORT=${APP_PORT}
APP_DB_PATH=${DATA_DIR}/data/app.db
APP_SCHEMA_PATH=${APP_DIR}/api/db/schema.sql
APP_ITEMS_PATH=${APP_DIR}/api/data/items.sample.json
APP_RULES_PATH=${APP_DIR}/api/data/item-rules.json
APP_WEB_ROOT=${APP_DIR}/api/wwwroot
ADMIN_USERNAME=${ADMIN_USER}
ADMIN_PASSWORD=${ADMIN_PASSWORD}
BOT_TOKEN=${BOT_TOKEN}
GAME_SERVER_KEY=${GAME_SERVER_KEY}
QUEUE_URL=http://127.0.0.1:${QUEUE_PORT}
QUEUE_INTERNAL_TOKEN=${QUEUE_INTERNAL_TOKEN}
EOF

cat > "$CONF_DIR/queue.env" <<EOF
QUEUE_PORT=${QUEUE_PORT}
QUEUE_DB_PATH=${DATA_DIR}/data/queue.db
QUEUE_SCHEMA_PATH=${APP_DIR}/queue/db/queue-schema.sql
QUEUE_INTERNAL_TOKEN=${QUEUE_INTERNAL_TOKEN}
EOF
chmod 600 "$CONF_DIR/api.env" "$CONF_DIR/queue.env"
chown root:"$SERVICE_USER" "$CONF_DIR/api.env" "$CONF_DIR/queue.env"

install -m 0644 "$SCRIPT_DIR/logistics-api.service" /etc/systemd/system/logistics-api.service
install -m 0644 "$SCRIPT_DIR/logistics-queue.service" /etc/systemd/system/logistics-queue.service
sed -i "s|__APP_PORT__|${APP_PORT}|g; s|__QUEUE_PORT__|${QUEUE_PORT}|g" /etc/systemd/system/logistics-api.service /etc/systemd/system/logistics-queue.service

cat > /etc/fail2ban/jail.d/mc-logistics.local <<'EOF'
[DEFAULT]
bantime = 1h
findtime = 10m
maxretry = 5

[sshd]
enabled = true
port = ssh
backend = systemd

[nginx-http-auth]
enabled = true
EOF

# Nginx reverse proxy (easy public URL on port 80).
install -m 0644 "$SCRIPT_DIR/nginx.conf" /etc/nginx/sites-available/mc-logistics
sed -i "s|__APP_PORT__|${APP_PORT}|g" /etc/nginx/sites-available/mc-logistics
ln -sf /etc/nginx/sites-available/mc-logistics /etc/nginx/sites-enabled/mc-logistics
rm -f /etc/nginx/sites-enabled/default
nginx -t
systemctl enable nginx fail2ban
systemctl restart fail2ban
systemctl restart nginx

systemctl daemon-reload
systemctl enable --now logistics-queue.service
sleep 1
systemctl enable --now logistics-api.service
sleep 2
systemctl --no-pager --full status logistics-queue.service logistics-api.service | sed -n '1,80p'
curl -fsS "http://127.0.0.1:${APP_PORT}/api/health" || true
echo
echo "Demo installed: http://<server-ip>/  admin: ${ADMIN_USER} / ${ADMIN_PASSWORD}"
echo "API port: ${APP_PORT}, queue internal port: ${QUEUE_PORT}, fail2ban: $(fail2ban-client version | head -1)"
