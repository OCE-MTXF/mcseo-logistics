PRAGMA journal_mode=WAL;
PRAGMA foreign_keys=ON;

CREATE TABLE IF NOT EXISTS schema_version (
    version INTEGER PRIMARY KEY,
    applied_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS items (
    item_key TEXT PRIMARY KEY,
    namespace_id TEXT NOT NULL UNIQUE,
    display_name TEXT NOT NULL,
    category TEXT NOT NULL,
    base_obtainable INTEGER NOT NULL DEFAULT 1,
    filter_reason TEXT,
    source_page TEXT,
    source_revision TEXT,
    updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS item_filter_overrides (
    item_key TEXT PRIMARY KEY,
    action TEXT NOT NULL CHECK (action IN ('allow','deny')),
    note TEXT,
    actor TEXT,
    updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS admin_users (
    id TEXT PRIMARY KEY,
    username TEXT NOT NULL UNIQUE,
    password_hash TEXT NOT NULL,
    created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS admin_sessions (
    id TEXT PRIMARY KEY,
    user_id TEXT NOT NULL,
    token_hash TEXT NOT NULL UNIQUE,
    csrf_token TEXT NOT NULL,
    created_at TEXT NOT NULL,
    expires_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS game_servers (
    id TEXT PRIMARY KEY,
    display_name TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'offline',
    last_seen_at TEXT,
    created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS server_keys (
    id TEXT PRIMARY KEY,
    server_id TEXT NOT NULL,
    key_hash TEXT NOT NULL,
    key_prefix TEXT NOT NULL,
    active INTEGER NOT NULL DEFAULT 1,
    created_at TEXT NOT NULL,
    revoked_at TEXT
);

CREATE TABLE IF NOT EXISTS server_nonces (
    server_id TEXT NOT NULL,
    nonce TEXT NOT NULL,
    seen_at TEXT NOT NULL,
    PRIMARY KEY (server_id, nonce)
);

CREATE TABLE IF NOT EXISTS game_server_commands (
    id TEXT PRIMARY KEY,
    server_id TEXT NOT NULL,
    type TEXT NOT NULL,
    payload_json TEXT,
    status TEXT NOT NULL DEFAULT 'pending',
    progress_json TEXT,
    result_json TEXT,
    created_by TEXT,
    created_at TEXT NOT NULL,
    claimed_at TEXT,
    completed_at TEXT
);

CREATE TABLE IF NOT EXISTS storage_slots (
    server_id TEXT NOT NULL,
    dimension TEXT NOT NULL,
    x INTEGER NOT NULL,
    y INTEGER NOT NULL,
    z INTEGER NOT NULL,
    container_type TEXT NOT NULL,
    slot INTEGER NOT NULL,
    item_id TEXT NOT NULL,
    quantity INTEGER NOT NULL,
    scan_id TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    PRIMARY KEY (server_id, dimension, x, y, z, container_type, slot, item_id)
);

CREATE TABLE IF NOT EXISTS inventory_stock (
    server_id TEXT NOT NULL,
    dimension TEXT NOT NULL,
    x INTEGER NOT NULL,
    y INTEGER NOT NULL,
    z INTEGER NOT NULL,
    container_type TEXT NOT NULL,
    item_id TEXT NOT NULL,
    reported_qty INTEGER NOT NULL DEFAULT 0,
    available_qty INTEGER NOT NULL DEFAULT 0,
    frozen_qty INTEGER NOT NULL DEFAULT 0,
    discrepancy_qty INTEGER NOT NULL DEFAULT 0,
    version INTEGER NOT NULL DEFAULT 0,
    updated_at TEXT NOT NULL,
    PRIMARY KEY (server_id, dimension, x, y, z, container_type, item_id)
);

CREATE TABLE IF NOT EXISTS applications (
    id TEXT PRIMARY KEY,
    game_id TEXT NOT NULL,
    requirement TEXT NOT NULL,
    item_id TEXT NOT NULL,
    quantity INTEGER NOT NULL,
    source_json TEXT NOT NULL,
    target_json TEXT NOT NULL,
    target_block TEXT,
    status TEXT NOT NULL,
    previous_status TEXT,
    version INTEGER NOT NULL DEFAULT 1,
    reject_reason TEXT,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    approved_at TEXT,
    approved_by TEXT
);

CREATE INDEX IF NOT EXISTS idx_applications_game ON applications(game_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_applications_status ON applications(status, created_at);

CREATE INDEX IF NOT EXISTS idx_applications_game_status ON applications(game_id, status, created_at DESC);

CREATE TABLE IF NOT EXISTS application_events (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    application_id TEXT NOT NULL,
    event_type TEXT NOT NULL,
    from_status TEXT,
    to_status TEXT,
    actor_type TEXT NOT NULL,
    actor_id TEXT NOT NULL,
    details_json TEXT,
    created_at TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS idx_application_events_app ON application_events(application_id);

CREATE TABLE IF NOT EXISTS approval_records (
    id TEXT PRIMARY KEY,
    subject_type TEXT NOT NULL,
    subject_id TEXT NOT NULL,
    decision TEXT NOT NULL,
    reason TEXT,
    admin_id TEXT NOT NULL,
    created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS change_requests (
    id TEXT PRIMARY KEY,
    application_id TEXT NOT NULL,
    old_target_json TEXT NOT NULL,
    new_target_json TEXT NOT NULL,
    old_quantity INTEGER NOT NULL,
    new_quantity INTEGER NOT NULL,
    status TEXT NOT NULL,
    reject_reason TEXT,
    requested_by TEXT NOT NULL,
    requested_at TEXT NOT NULL,
    decided_by TEXT,
    decided_at TEXT,
    bot_confirmed_at TEXT,
    expires_at TEXT,
    broker_message_id TEXT
);

CREATE INDEX IF NOT EXISTS idx_change_requests_active_app ON change_requests(application_id, requested_at DESC)
    WHERE status IN ('pending','awaiting_bot');

CREATE TABLE IF NOT EXISTS termination_requests (
    id TEXT PRIMARY KEY,
    application_id TEXT NOT NULL,
    reason TEXT NOT NULL,
    requested_by_type TEXT NOT NULL,
    requested_by TEXT NOT NULL,
    status TEXT NOT NULL,
    decided_by TEXT,
    decided_at TEXT,
    stage TEXT NOT NULL,
    created_at TEXT NOT NULL,
    broker_message_id TEXT
);

CREATE INDEX IF NOT EXISTS idx_termination_requests_active_app ON termination_requests(application_id, created_at DESC)
    WHERE status IN ('pending','approved') AND stage NOT IN ('completed','rejected','force_terminated');

CREATE TABLE IF NOT EXISTS delivery_tasks (
    id TEXT PRIMARY KEY,
    application_id TEXT NOT NULL,
    task_type TEXT NOT NULL DEFAULT 'transport',
    status TEXT NOT NULL,
    source_json TEXT NOT NULL,
    target_json TEXT NOT NULL,
    target_block TEXT,
    item_id TEXT NOT NULL,
    quantity INTEGER NOT NULL,
    broker_message_id TEXT,
    attempts INTEGER NOT NULL DEFAULT 0,
    last_error TEXT,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    claimed_at TEXT,
    completed_at TEXT
);

CREATE TABLE IF NOT EXISTS recovery_tasks (
    id TEXT PRIMARY KEY,
    application_id TEXT NOT NULL,
    origin_task_id TEXT NOT NULL,
    status TEXT NOT NULL,
    source_json TEXT NOT NULL,
    target_json TEXT NOT NULL,
    item_id TEXT NOT NULL,
    moved_qty INTEGER NOT NULL,
    recovered_qty INTEGER NOT NULL DEFAULT 0,
    missing_qty INTEGER NOT NULL DEFAULT 0,
    broker_message_id TEXT,
    attempts INTEGER NOT NULL DEFAULT 0,
    last_error TEXT,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    completed_at TEXT
);

CREATE TABLE IF NOT EXISTS inventory_transactions (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    event_key TEXT NOT NULL UNIQUE,
    application_id TEXT,
    task_id TEXT,
    item_id TEXT NOT NULL,
    kind TEXT NOT NULL,
    quantity INTEGER NOT NULL,
    before_available INTEGER NOT NULL,
    after_available INTEGER NOT NULL,
    before_frozen INTEGER NOT NULL,
    after_frozen INTEGER NOT NULL,
    before_discrepancy INTEGER NOT NULL,
    after_discrepancy INTEGER NOT NULL,
    actor TEXT NOT NULL,
    created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS inventory_discrepancies (
    id TEXT PRIMARY KEY,
    application_id TEXT NOT NULL,
    task_id TEXT NOT NULL,
    item_id TEXT NOT NULL,
    server_id TEXT NOT NULL,
    dimension TEXT NOT NULL,
    x INTEGER NOT NULL,
    y INTEGER NOT NULL,
    z INTEGER NOT NULL,
    container_type TEXT NOT NULL,
    quantity INTEGER NOT NULL,
    status TEXT NOT NULL DEFAULT 'open',
    resolution TEXT,
    resolved_by TEXT,
    resolved_at TEXT,
    note TEXT,
    created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS alerts (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    level TEXT NOT NULL,
    code TEXT NOT NULL,
    message TEXT NOT NULL,
    application_id TEXT,
    task_id TEXT,
    acknowledged INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS audit_logs (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    actor_type TEXT NOT NULL,
    actor_id TEXT NOT NULL,
    action TEXT NOT NULL,
    subject_type TEXT,
    subject_id TEXT,
    details_json TEXT,
    ip TEXT,
    created_at TEXT NOT NULL
);

-- Fabric mod region scans, grouped by channel and container.
CREATE TABLE IF NOT EXISTS channel_scan_runs (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    server_id TEXT NOT NULL,
    scan_id TEXT NOT NULL,
    channel_id TEXT NOT NULL,
    dimension TEXT NOT NULL,
    container_count INTEGER NOT NULL DEFAULT 0,
    record_count INTEGER NOT NULL DEFAULT 0,
    mixed_container_count INTEGER NOT NULL DEFAULT 0,
    captured_at TEXT,
    created_at TEXT NOT NULL,
    UNIQUE(server_id, scan_id, channel_id)
);

CREATE TABLE IF NOT EXISTS channel_containers (
    server_id TEXT NOT NULL,
    channel_id TEXT NOT NULL,
    dimension TEXT NOT NULL,
    x INTEGER NOT NULL,
    y INTEGER NOT NULL,
    z INTEGER NOT NULL,
    container_type TEXT NOT NULL,
    item_kinds INTEGER NOT NULL DEFAULT 0,
    total_quantity INTEGER NOT NULL DEFAULT 0,
    has_different_items INTEGER NOT NULL DEFAULT 0,
    last_scan_id TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    PRIMARY KEY (server_id, channel_id, dimension, x, y, z)
);

CREATE TABLE IF NOT EXISTS channel_container_items (
    server_id TEXT NOT NULL,
    channel_id TEXT NOT NULL,
    dimension TEXT NOT NULL,
    x INTEGER NOT NULL,
    y INTEGER NOT NULL,
    z INTEGER NOT NULL,
    item_id TEXT NOT NULL,
    quantity INTEGER NOT NULL,
    has_different_items INTEGER NOT NULL DEFAULT 0,
    last_scan_id TEXT NOT NULL,
    updated_at TEXT NOT NULL,
    PRIMARY KEY (server_id, channel_id, dimension, x, y, z, item_id)
);

CREATE INDEX IF NOT EXISTS idx_channel_containers_channel ON channel_containers(server_id, channel_id, updated_at);
CREATE INDEX IF NOT EXISTS idx_channel_containers_page
    ON channel_containers(channel_id, dimension, x, y, z, server_id);
CREATE INDEX IF NOT EXISTS idx_channel_containers_position
    ON channel_containers(server_id, x, y, z, updated_at DESC, channel_id, dimension);
CREATE INDEX IF NOT EXISTS idx_channel_runs_channel ON channel_scan_runs(server_id, channel_id, created_at);

CREATE TABLE IF NOT EXISTS bot_tokens (
    id TEXT PRIMARY KEY,
    server_id TEXT NOT NULL,
    token_hash TEXT NOT NULL UNIQUE,
    name TEXT NOT NULL,
    active INTEGER NOT NULL DEFAULT 1,
    created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS app_settings (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL
);

INSERT OR IGNORE INTO schema_version(version, applied_at)
VALUES (1, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
