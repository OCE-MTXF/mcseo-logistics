#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/../../.." && pwd)"
OUT="${OUT_DIR:-$ROOT/artifacts/linux}"
VERSION="${VERSION:-1.0.0}"

rm -rf "$OUT"
mkdir -p "$OUT/api" "$OUT/queue" "$OUT/bot-simulator"

echo "==> Publishing Logistics.Api (linux-x64, self-contained)"
dotnet publish "$ROOT/网页后端/src/Logistics.Api/Logistics.Api.csproj" \
  -c Release -r linux-x64 --self-contained true \
  -p:Version="$VERSION" -p:PublishSingleFile=false \
  -o "$OUT/api"

echo "==> Publishing Logistics.QueueBroker (linux-x64, self-contained)"
dotnet publish "$ROOT/网页后端/src/Logistics.QueueBroker/Logistics.QueueBroker.csproj" \
  -c Release -r linux-x64 --self-contained true \
  -p:Version="$VERSION" -p:PublishSingleFile=false \
  -o "$OUT/queue"

echo "==> Publishing Logistics.BotSimulator (linux-x64, self-contained)"
dotnet publish "$ROOT/网页后端/src/Logistics.BotSimulator/Logistics.BotSimulator.csproj" \
  -c Release -r linux-x64 --self-contained true \
  -p:Version="$VERSION" -p:PublishSingleFile=false \
  -o "$OUT/bot-simulator"

mkdir -p "$OUT/api/wwwroot" "$OUT/api/db" "$OUT/api/data"
cp -R "$ROOT/网页前端/public/." "$OUT/api/wwwroot/"
cp "$ROOT/网页后端/db/schema.sql" "$OUT/api/db/schema.sql"
cp "$ROOT/网页后端/db/queue-schema.sql" "$OUT/queue/db/queue-schema.sql"
cp "$ROOT/网页后端/data/items.sample.json" "$OUT/api/data/items.sample.json"
cp "$ROOT/网页后端/data/item-rules.json" "$OUT/api/data/item-rules.json"
cp "$SCRIPT_DIR/install.sh" "$SCRIPT_DIR/logistics-api.service" "$SCRIPT_DIR/logistics-queue.service" "$SCRIPT_DIR/nginx.conf" "$OUT/"
chmod +x "$OUT/api/Logistics.Api" "$OUT/queue/Logistics.QueueBroker" "$OUT/bot-simulator/Logistics.BotSimulator" "$OUT/install.sh"

( cd "$OUT" && tar -czf "$ROOT/artifacts/mc-logistics-linux.tar.gz" . )
echo "==> Linux publish complete: $OUT"
echo "==> Upload archive: $ROOT/artifacts/mc-logistics-linux.tar.gz"
du -sh "$OUT"/*
