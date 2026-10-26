import type { DatabaseSync } from 'node:sqlite'

/**
 * 数据库迁移（版本化）。
 *
 * 为什么需要：原先一张张 `CREATE TABLE IF NOT EXISTS` + 「老库补列」的零散
 * `PRAGMA table_info` / `ALTER TABLE ... catch{}`，问题有三：
 *   1) 加列失败被 catch 吞掉，坏了没人知道；
 *   2) 多步 schema 变更无法整体回滚（一半成功一半失败会把库带到中间状态）；
 *   3) 没有任何版本记录，无法判断某个库到底处于哪一版。
 *
 * 现在：schema 变更统一登记在 MIGRATIONS 里，按 version 递增执行，
 * 每个迁移一个事务，成功后把 PRAGMA user_version 推到该版本 —— 执行到哪一版一目了然，
 * 失败则整体回滚并抛出，不会留下半截 schema。
 *
 * 新增变更的做法：往数组末尾追加 { version: N+1, name, sql }，**不要改历史项**。
 */
export interface Migration {
  version: number
  name: string
  sql: string
  /**
   * 该迁移是否已在「版本化之前」被手工应用过（历史库）。
   * 返回 true 时跳过 sql 执行，但仍然推进版本号 —— 用于把老库平滑纳入版本管理。
   * 典型场景：老代码用 ad-hoc ALTER 加过某个列，这里重复执行会报 duplicate column。
   */
  isAlreadyApplied?: (db: DatabaseSync) => boolean
}

export const MIGRATIONS: Migration[] = [
  {
    version: 1,
    name: 'baseline-tables',
    // 基线：把版本化之前就存在的全部建表语句原样收编。
    // 全部是 IF NOT EXISTS，故对已有库执行是幂等的。
    sql: `
    CREATE TABLE IF NOT EXISTS devices (
      device_id     TEXT PRIMARY KEY,
      first_seen    TEXT NOT NULL,
      last_seen     TEXT NOT NULL,
      app_version   TEXT NOT NULL DEFAULT '',
      group_name    TEXT NOT NULL DEFAULT '',
      latest_report TEXT
    );

    CREATE TABLE IF NOT EXISTS device_reports (
      id        INTEGER PRIMARY KEY AUTOINCREMENT,
      device_id TEXT NOT NULL,
      ts        TEXT NOT NULL,
      seq       INTEGER NOT NULL DEFAULT 0,
      payload   TEXT NOT NULL
    );
    CREATE INDEX IF NOT EXISTS idx_reports_device ON device_reports(device_id, id DESC);

    CREATE TABLE IF NOT EXISTS upgrade_tasks (
      id                   TEXT PRIMARY KEY,
      version              TEXT NOT NULL,
      package_url          TEXT NOT NULL,
      sha256               TEXT,
      size                 INTEGER,
      scope_type           TEXT NOT NULL DEFAULT 'all',
      scope_device_ids     TEXT,
      scope_groups         TEXT,
      min_current_version  TEXT,
      window_start         TEXT,
      window_end           TEXT,
      force_upgrade        INTEGER NOT NULL DEFAULT 0,
      release_note         TEXT,
      status               TEXT NOT NULL DEFAULT 'active',
      created_at           TEXT NOT NULL
    );

    CREATE TABLE IF NOT EXISTS upgrade_reports (
      id        INTEGER PRIMARY KEY AUTOINCREMENT,
      ts        TEXT NOT NULL,
      device_id TEXT NOT NULL,
      task_id   TEXT NOT NULL,
      version   TEXT,
      stage     TEXT,
      result    TEXT,
      message   TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_ureports_task ON upgrade_reports(task_id, id DESC);

    CREATE TABLE IF NOT EXISTS nginx_tasks (
      id                   TEXT PRIMARY KEY,
      type                 TEXT NOT NULL,            -- 'web' | 'config' | 'command'
      version              TEXT NOT NULL,
      package_url          TEXT,
      sha256               TEXT,
      size                 INTEGER,
      config_text          TEXT,
      action               TEXT,                     -- command 任务的动作：reload/restart/start/stop
      scope_type           TEXT NOT NULL DEFAULT 'all',
      scope_device_ids     TEXT,
      scope_groups         TEXT,
      force                INTEGER NOT NULL DEFAULT 0,
      status               TEXT NOT NULL DEFAULT 'active',
      created_at           TEXT NOT NULL
    );

    CREATE TABLE IF NOT EXISTS nginx_reports (
      id        INTEGER PRIMARY KEY AUTOINCREMENT,
      ts        TEXT NOT NULL,
      device_id TEXT NOT NULL,
      task_id   TEXT NOT NULL,
      type      TEXT,
      stage     TEXT,
      result    TEXT,
      message   TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_nginx_reports_task ON nginx_reports(task_id, id DESC);

    CREATE TABLE IF NOT EXISTS nginx_manifest (
      version TEXT PRIMARY KEY,
      files   TEXT NOT NULL                       -- JSON: { relPath: sha256 }
    );

    CREATE TABLE IF NOT EXISTS nginx_config (
      id         INTEGER PRIMARY KEY AUTOINCREMENT,
      ts         TEXT NOT NULL,
      config_text TEXT NOT NULL,
      note       TEXT
    );

    -- 系统管理任务（命令类型：restart-program 重启程序 / reboot 系统重启 / shutdown 关机）
    -- 列结构与 nginx_tasks 保持一致，便于 INSERT/查询同构
    CREATE TABLE IF NOT EXISTS system_tasks (
      id                   TEXT PRIMARY KEY,
      type                 TEXT NOT NULL,            -- 'command'
      version              TEXT NOT NULL,
      package_url          TEXT,
      sha256               TEXT,
      size                 INTEGER,
      config_text          TEXT,
      action               TEXT,                     -- restart-program / reboot / shutdown
      scope_type           TEXT NOT NULL DEFAULT 'all',
      scope_device_ids     TEXT,
      scope_groups         TEXT,
      force                INTEGER NOT NULL DEFAULT 0,
      status               TEXT NOT NULL DEFAULT 'active',
      created_at           TEXT NOT NULL
    );

    CREATE TABLE IF NOT EXISTS system_reports (
      id        INTEGER PRIMARY KEY AUTOINCREMENT,
      ts        TEXT NOT NULL,
      device_id TEXT NOT NULL,
      task_id   TEXT NOT NULL,
      type      TEXT,
      stage     TEXT,
      result    TEXT,
      message   TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_system_reports_task ON system_reports(task_id, id DESC);

    -- 终端配置下发：全局默认值（所有终端共用）
    CREATE TABLE IF NOT EXISTS config_settings (
      key        TEXT PRIMARY KEY,
      value      TEXT NOT NULL,                     -- JSON 序列化后的配置值
      updated_at TEXT NOT NULL
    );

    -- 终端配置下发：按设备覆盖（覆盖同名全局键）
    CREATE TABLE IF NOT EXISTS device_config_settings (
      device_id  TEXT NOT NULL,
      key        TEXT NOT NULL,
      value      TEXT NOT NULL,
      updated_at TEXT NOT NULL,
      PRIMARY KEY (device_id, key)
    );

    -- 配置版本号（单行表）：任一配置项增/改/删即自增，终端据此判断是否需要重新拉取
    CREATE TABLE IF NOT EXISTS config_meta (
      id         INTEGER PRIMARY KEY CHECK (id = 1),
      version    INTEGER NOT NULL DEFAULT 0,
      updated_at TEXT NOT NULL
    );
    `
  },
  {
    version: 2,
    name: 'nginx-tasks-action-column',
    // 老库在版本化之前用 ad-hoc ALTER 补过这一列；SQLite 无 ADD COLUMN IF NOT EXISTS，
    // 重复执行会报 duplicate column，故用列存在性做守卫。
    isAlreadyApplied: (db) => hasColumn(db, 'nginx_tasks', 'action'),
    sql: `ALTER TABLE nginx_tasks ADD COLUMN action TEXT`
  },
  {
    version: 3,
    name: 'audit-and-log-tables',
    // 这两张表原先在 store.ts 里内联建（注释写「仅新增表、不动既有 schema 块」），
    // 现统一收编进迁移：全仓 schema 只在这一处变更。CREATE IF NOT EXISTS 对老库幂等。
    sql: `
    CREATE TABLE IF NOT EXISTS admin_op_logs (
        id          INTEGER PRIMARY KEY AUTOINCREMENT,
        ts          TEXT NOT NULL,
        method      TEXT NOT NULL DEFAULT '',
        path        TEXT NOT NULL DEFAULT '',
        action      TEXT NOT NULL DEFAULT '',
        target      TEXT NOT NULL DEFAULT '',
        summary     TEXT NOT NULL DEFAULT '',
        ok          INTEGER NOT NULL DEFAULT 1,
        status_code INTEGER NOT NULL DEFAULT 0,
        ip          TEXT NOT NULL DEFAULT '',
        duration_ms INTEGER NOT NULL DEFAULT 0
      );
      CREATE INDEX IF NOT EXISTS idx_oplogs_id ON admin_op_logs(id DESC);

    CREATE TABLE IF NOT EXISTS log_tasks (
        id         TEXT PRIMARY KEY,
        device_id  TEXT NOT NULL,
        kind       TEXT NOT NULL,                       -- inventory（列清单） | file（取文件）
        type       TEXT,
        file_name  TEXT,
        status     TEXT NOT NULL DEFAULT 'pending',     -- pending | dispatched | done | failed
        payload    TEXT,
        message    TEXT,
        created_at TEXT NOT NULL,
        updated_at TEXT
      );
      CREATE INDEX IF NOT EXISTS idx_log_tasks_dev ON log_tasks(device_id, status, id DESC);
    `
  },
  {
    version: 4,
    name: 'device-groups-table',
    // 分组从「设备上的字符串字段」升级为独立表：可以建空分组、写备注、软删；
    // 首次迁移把现有 devices.group_name 去重回填，保证老分组立即出现在列表里。
    // 注意：设备归属仍以 devices.group_name 为准（单一事实来源），本表只存分组的"身份"。
    sql: `
      CREATE TABLE IF NOT EXISTS device_groups (
        name       TEXT PRIMARY KEY,
        note       TEXT NOT NULL DEFAULT '',
        created_at TEXT NOT NULL,
        deleted_at TEXT
      );
      INSERT OR IGNORE INTO device_groups (name, note, created_at)
        SELECT DISTINCT group_name, '', datetime('now') FROM devices WHERE group_name <> '';
    `
  },
  {
    version: 5,
    name: 'device-soft-delete',
    // 设备台账的「删除」改为逻辑删除：只写 deleted_at，列表默认过滤。
    // 终端仍在上报也不会"复活"——上报 upsert 只更新 last_seen/app_version/latest_report，不碰 deleted_at。
    sql: `ALTER TABLE devices ADD COLUMN deleted_at TEXT;`
  },
  {
    version: 6,
    name: 'device-group-members',
    // 一台设备可属于**多个**分组：新增多对多成员表。
    // 首次迁移把 devices.group_name 全部回填为成员，保证老的单分组归属不丢。
    // devices.group_name 继续保留，作为"主分组"（升级/前端按 groups 作用域下发时仍按它匹配）。
    sql: `
      CREATE TABLE IF NOT EXISTS device_group_members (
        device_id  TEXT NOT NULL,
        group_name TEXT NOT NULL,
        created_at TEXT NOT NULL,
        PRIMARY KEY (device_id, group_name)
      );
      CREATE INDEX IF NOT EXISTS idx_dgm_group ON device_group_members(group_name);
      INSERT OR IGNORE INTO device_group_members (device_id, group_name, created_at)
        SELECT device_id, group_name, datetime('now') FROM devices WHERE group_name <> '';
    `
  },
  {
    version: 7,
    name: 'accounts-roles-actor',
    // ① 账号体系：admin_users（scrypt 口令哈希）+ admin_sessions（会话令牌，库存 sha256）。
    //    管理员密钥（data/admin-token）继续作为超级入口，账号是它的分身与降权手段。
    // ② 审计归因：admin_op_logs 加 actor 列——写操作者从此可区分
    //    （master-key / 账号用户名 / readonly-token）。
    sql: `
      ALTER TABLE admin_op_logs ADD COLUMN actor TEXT NOT NULL DEFAULT '';

      CREATE TABLE IF NOT EXISTS admin_users (
        id            INTEGER PRIMARY KEY AUTOINCREMENT,
        username      TEXT NOT NULL UNIQUE,
        password_hash TEXT NOT NULL,
        role          TEXT NOT NULL DEFAULT 'editor',
        enabled       INTEGER NOT NULL DEFAULT 1,
        note          TEXT NOT NULL DEFAULT '',
        created_at    TEXT NOT NULL,
        last_login_at TEXT
      );

      CREATE TABLE IF NOT EXISTS admin_sessions (
        token_hash TEXT PRIMARY KEY,
        user_id    INTEGER NOT NULL,
        created_at TEXT NOT NULL,
        expires_at TEXT NOT NULL
      );
      CREATE INDEX IF NOT EXISTS idx_sessions_user ON admin_sessions(user_id);
      CREATE INDEX IF NOT EXISTS idx_sessions_expires ON admin_sessions(expires_at);
    `
  },
  {
    version: 8,
    name: 'self-check-history',
    // 初始化自检的历史留痕：每次跑完落一行，页面展示「最近 N 次」（只看最后一次
    // 无法判断「一直是绿的」还是「刚变绿」）。items 存 JSON，failed 由服务端预先抽出。
    sql: `
      CREATE TABLE IF NOT EXISTS self_checks (
        id      INTEGER PRIMARY KEY AUTOINCREMENT,
        ts      TEXT NOT NULL,
        ok      INTEGER NOT NULL DEFAULT 0,
        actor   TEXT NOT NULL DEFAULT '',
        failed  TEXT NOT NULL DEFAULT '',
        items   TEXT NOT NULL DEFAULT '[]'
      );
      CREATE INDEX IF NOT EXISTS idx_self_checks_id ON self_checks(id DESC);
    `
  },
  {
    version: 9,
    name: 'admin-roles-table',
    // 角色从「代码里写死的三个预设」升级为数据库表：支持自定义角色、编辑权限点。
    // 内置三角色的种子不放在这里，而是由 admin-roles.ts 的 ensureBuiltinRoles() 在启动时补齐
    // （权限清单只有一份来源 = roles.ts，避免迁移里复制一份后两边漂移）。
    sql: `
      CREATE TABLE IF NOT EXISTS admin_roles (
        role_key    TEXT PRIMARY KEY,
        label       TEXT NOT NULL,
        permissions TEXT NOT NULL,                      -- JSON 数组：权限点 key（TEXT 不带默认值，兼容 MySQL）
        builtin     INTEGER NOT NULL DEFAULT 0,
        locked      INTEGER NOT NULL DEFAULT 0,          -- 1 = 管理员角色：不可改、不可删
        created_at  TEXT NOT NULL,
        updated_at  TEXT NOT NULL
      );
    `
  }
]

/** 当前 schema 版本 = 最后一个迁移的版本号 */
export const SCHEMA_VERSION = MIGRATIONS[MIGRATIONS.length - 1].version

/** 表里是否已有该列（用于把历史 ad-hoc 变更纳入版本管理） */
export function hasColumn(db: DatabaseSync, table: string, column: string): boolean {
  const rows = db.prepare(`PRAGMA table_info(${table})`).all() as any[]
  return rows.some(r => String(r.name).toLowerCase() === column.toLowerCase())
}

export interface MigrationResult {
  from: number
  to: number
  applied: string[]
  skipped: string[]
}

/**
 * 按版本顺序执行未应用的迁移。单条迁移失败会回滚该条并抛出，
 * 已成功的迁移保持生效（逐条事务，不做全局事务 —— 建表类 DDL 无法跨版本回滚）。
 */
export function applyMigrations(
  db: DatabaseSync,
  log: (message: string) => void = () => {}
): MigrationResult {
  const row = db.prepare('PRAGMA user_version').get() as any
  const from = Number(row?.user_version ?? 0)
  const applied: string[] = []
  const skipped: string[] = []

  for (const migration of MIGRATIONS) {
    if (migration.version <= from) continue

    const already = migration.isAlreadyApplied ? migration.isAlreadyApplied(db) : false

    db.exec('BEGIN')
    try {
      if (!already) db.exec(migration.sql)
      db.exec(`PRAGMA user_version = ${migration.version}`)
      db.exec('COMMIT')
    } catch (err) {
      db.exec('ROLLBACK')
      throw new Error(
        `数据库迁移失败（v${migration.version} ${migration.name}）：${(err as Error).message}`
      )
    }

    if (already) {
      skipped.push(migration.name)
      log(`迁移 v${migration.version} ${migration.name}：检测到已应用，跳过执行（仅更新版本号）`)
    } else {
      applied.push(migration.name)
      log(`迁移 v${migration.version} ${migration.name}：已应用`)
    }
  }

  if (applied.length === 0 && skipped.length === 0) {
    log(`数据库已是最新版本 v${from}`)
  }

  return { from, to: SCHEMA_VERSION, applied, skipped }
}
