PRAGMA journal_mode=WAL;

CREATE TABLE IF NOT EXISTS queue_messages (
    id TEXT PRIMARY KEY,
    type TEXT NOT NULL,
    priority INTEGER NOT NULL DEFAULT 10,
    partition_key TEXT NOT NULL,
    application_id TEXT,
    task_id TEXT,
    server_id TEXT,
    source_json TEXT,
    target_json TEXT,
    payload_json TEXT,
    status TEXT NOT NULL DEFAULT 'queued',
    attempts INTEGER NOT NULL DEFAULT 0,
    max_attempts INTEGER NOT NULL DEFAULT 5,
    dedup_key TEXT NOT NULL UNIQUE,
    available_at TEXT NOT NULL,
    lease_until TEXT,
    claimed_by TEXT,
    last_error TEXT,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    delivered_at TEXT,
    dead_at TEXT
);

CREATE INDEX IF NOT EXISTS idx_queue_ready ON queue_messages(status, available_at, priority DESC, created_at);
CREATE INDEX IF NOT EXISTS idx_queue_partition ON queue_messages(partition_key, status);

CREATE TABLE IF NOT EXISTS queue_events (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    message_id TEXT NOT NULL,
    action TEXT NOT NULL,
    actor TEXT,
    detail TEXT,
    created_at TEXT NOT NULL
);
