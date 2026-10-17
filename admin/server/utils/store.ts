import { DatabaseSync } from 'node:sqlite'
import fs from 'node:fs'
import path from 'node:path'
import zlib from 'node:zlib'
import crypto from 'node:crypto'

/**
 * 存储层：SQLite（Node 内置 node:sqlite，单文件库 admin/data/admin.db）
 */

export interface ReportModuleStatus {
  name: string
  status: 'online' | 'offline' | 'warning' | 'error'
  detail?: Record<string, any>
}

export interface StatusReportPayload {
  protocolVersion?: string
  deviceId: string
  /** 终端显示名称（终端「连接配置」中可修改，随上报发送） */
  deviceName?: string
  appVersion?: string
  timestamp: string
  seq: number
  system?: Record<string, any>
  modules?: ReportModuleStatus[]
}

export interface DeviceView {
  deviceId: string
  /** 终端显示名称，未设置时为空串（页面回落显示设备 ID） */
  deviceName: string
  appVersion: string
  group: string
  firstSeen: string
  lastSeen: string
  online: boolean
  system: Record<string, any>
  modules: ReportModuleStatus[]
  reportCount: number
}

export interface UpgradeTask {
  id: string
  version: string
  packageUrl: string
  sha256?: string
  size?: number
  scope: {
    type: 'all' | 'deviceIds' | 'groups'
    deviceIds?: string[]
    groups?: string[]
    minCurrentVersion?: string
  }
  window?: { start?: string; end?: string }
  forceUpgrade: boolean
  releaseNote?: string
  status: 'active' | 'cancelled'
  createdAt: string
}

export interface UpgradeTaskStats {
  reachedDevices: number
  successDevices: number
  failedDevices: number
  checkingDevices: number
}

const DATA_DIR = path.join(process.cwd(), 'data')
const DB_FILE = path.join(DATA_DIR, 'admin.db')
const PACKAGE_DIR = path.join(DATA_DIR, 'packages')

const REPORT_HISTORY_LIMIT = 200
const UPGRADE_REPORT_LIMIT = 2000

// HMR 重载时复用同一连接
const g = globalThis as any
if (!g.__machineAdminSqlite) {
  fs.mkdirSync(DATA_DIR, { recursive: true })
  const db = new DatabaseSync(DB_FILE)
  db.exec(`
    PRAGMA journal_mode = WAL;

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
  `)

  // 轻量迁移：老库补列（SQLite 无 IF NOT EXISTS for ADD COLUMN）
  const cols = (db.prepare('PRAGMA table_info(nginx_tasks)').all() as any[]).map(c => c.name)
  if (!cols.includes('action')) {
    try { db.exec('ALTER TABLE nginx_tasks ADD COLUMN action TEXT') } catch { /* 已存在则忽略 */ }
  }

  g.__machineAdminSqlite = db
}

const db = g.__machineAdminSqlite as DatabaseSync

// ---------- 设备 / 状态上报 ----------

export function recordStatusReport(report: StatusReportPayload) {
  const now = new Date().toISOString()
  db.prepare(`
    INSERT INTO devices (device_id, first_seen, last_seen, app_version, latest_report)
    VALUES (?, ?, ?, ?, ?)
    ON CONFLICT(device_id) DO UPDATE SET
      last_seen = excluded.last_seen,
      app_version = CASE WHEN excluded.app_version != '' THEN excluded.app_version ELSE devices.app_version END,
      latest_report = excluded.latest_report
  `).run(report.deviceId, now, now, report.appVersion ?? '', JSON.stringify(report))

  db.prepare('INSERT INTO device_reports (device_id, ts, seq, payload) VALUES (?, ?, ?, ?)')
    .run(report.deviceId, report.timestamp ?? now, report.seq ?? 0, JSON.stringify(report))

  // 只保留每台设备最近 N 条历史
  db.prepare(`
    DELETE FROM device_reports WHERE device_id = ? AND id NOT IN (
      SELECT id FROM device_reports WHERE device_id = ? ORDER BY id DESC LIMIT ?
    )
  `).run(report.deviceId, report.deviceId, REPORT_HISTORY_LIMIT)
}

function parseLatest(raw: string | null | undefined): StatusReportPayload | null {
  try {
    return raw ? JSON.parse(raw) : null
  } catch {
    return null
  }
}

export function isDeviceOnline(lastSeen: string): boolean {
  return Date.now() - new Date(lastSeen).getTime() < 3 * 60_000
}

export function listDevices(): DeviceView[] {
  const rows = db.prepare(`
    SELECT d.device_id, d.first_seen, d.last_seen, d.app_version, d.group_name, d.latest_report,
           (SELECT COUNT(*) FROM device_reports r WHERE r.device_id = d.device_id) AS report_count
    FROM devices d ORDER BY d.last_seen DESC
  `).all() as any[]

  return rows.map(r => {
    const latest = parseLatest(r.latest_report)
    return {
      deviceId: r.device_id,
      deviceName: latest?.deviceName ?? '',
      appVersion: r.app_version,
      group: r.group_name,
      firstSeen: r.first_seen,
      lastSeen: r.last_seen,
      online: isDeviceOnline(r.last_seen),
      system: latest?.system ?? {},
      modules: latest?.modules ?? [],
      reportCount: Number(r.report_count)
    }
  })
}

export function getDeviceDetail(deviceId: string) {
  const row = db.prepare('SELECT * FROM devices WHERE device_id = ?').get(deviceId) as any
  if (!row) return null

  const history = db.prepare(
    'SELECT ts, seq, payload FROM device_reports WHERE device_id = ? ORDER BY id DESC LIMIT ?'
  ).all(deviceId, REPORT_HISTORY_LIMIT) as any[]

  const latest = parseLatest(row.latest_report)
  const reportCount = Number(
    (db.prepare('SELECT COUNT(*) AS n FROM device_reports WHERE device_id = ?').get(deviceId) as any)?.n ?? 0
  )
  return {
    deviceId: row.device_id,
    appVersion: row.app_version,
    group: row.group_name,
    firstSeen: row.first_seen,
    lastSeen: row.last_seen,
    online: isDeviceOnline(row.last_seen),
    reportCount,
    latest,
    history: history.map(h => {
      const parsed = parseLatest(h.payload)
      return {
        timestamp: h.ts,
        seq: Number(h.seq),
        system: parsed?.system ?? {},
        modules: parsed?.modules?.map((m: ReportModuleStatus) => ({ name: m.name, status: m.status })) ?? []
      }
    })
  }
}

/**
 * 设备历史上报日志分页查询（最新在前）。
 * 保留策略不变（每设备最近 REPORT_HISTORY_LIMIT 条），此处只做分页读取。
 */
export function listDeviceReports(deviceId: string, page = 1, pageSize = 20) {
  const p = Math.max(1, Math.floor(Number(page)) || 1)
  const size = Math.min(Math.max(1, Math.floor(Number(pageSize)) || 20), 100)

  const totalRow = db.prepare('SELECT COUNT(*) AS n FROM device_reports WHERE device_id = ?').get(deviceId) as any
  const total = Number(totalRow?.n ?? 0)

  const rows = db.prepare(
    'SELECT ts, seq, payload FROM device_reports WHERE device_id = ? ORDER BY id DESC LIMIT ? OFFSET ?'
  ).all(deviceId, size, (p - 1) * size) as any[]

  return {
    items: rows.map(h => {
      const parsed = parseLatest(h.payload)
      return {
        timestamp: h.ts,
        seq: Number(h.seq),
        appVersion: parsed?.appVersion ?? '',
        system: parsed?.system ?? {},
        modules: parsed?.modules?.map((m: ReportModuleStatus) => ({ name: m.name, status: m.status })) ?? []
      }
    }),
    total,
    page: p,
    pageSize: size,
    totalPages: Math.max(1, Math.ceil(total / size))
  }
}

// 设置单台设备的分组（groups 升级范围的写入口）
export function updateDeviceGroup(deviceId: string, group: string): boolean {
  const res = db.prepare('UPDATE devices SET group_name = ? WHERE device_id = ?')
    .run(group ?? '', deviceId)
  return res.changes > 0
}

// 批量设置分组（按 deviceId 列表）
export function bulkSetGroup(deviceIds: string[], group: string): number {
  const stmt = db.prepare('UPDATE devices SET group_name = ? WHERE device_id = ?')
  let n = 0
  for (const id of deviceIds.filter(Boolean)) {
    n += stmt.run(group ?? '', id).changes
  }
  return n
}

// 已存在的非空分组名（供发布升级时选择）
export function listGroups(): string[] {
  const rows = db.prepare(
    "SELECT DISTINCT group_name FROM devices WHERE group_name != '' ORDER BY group_name"
  ).all() as any[]
  return rows.map(r => r.group_name)
}

// ---------- 升级任务 ----------

function rowToTask(r: any): UpgradeTask {
  return {
    id: r.id,
    version: r.version,
    packageUrl: r.package_url,
    sha256: r.sha256 ?? undefined,
    size: r.size == null ? undefined : Number(r.size),
    scope: {
      type: r.scope_type,
      deviceIds: r.scope_device_ids ? JSON.parse(r.scope_device_ids) : undefined,
      groups: r.scope_groups ? JSON.parse(r.scope_groups) : undefined,
      minCurrentVersion: r.min_current_version ?? undefined
    },
    window: (r.window_start || r.window_end)
      ? { start: r.window_start ?? undefined, end: r.window_end ?? undefined }
      : undefined,
    forceUpgrade: !!Number(r.force_upgrade),
    releaseNote: r.release_note ?? undefined,
    status: r.status,
    createdAt: r.created_at
  }
}

export function createTask(task: UpgradeTask): UpgradeTask {
  db.prepare(`
    INSERT INTO upgrade_tasks (
      id, version, package_url, sha256, size, scope_type, scope_device_ids, scope_groups,
      min_current_version, window_start, window_end, force_upgrade, release_note, status, created_at
    ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
  `).run(
    task.id, task.version, task.packageUrl, task.sha256 ?? null, task.size ?? null,
    task.scope.type,
    task.scope.deviceIds ? JSON.stringify(task.scope.deviceIds) : null,
    task.scope.groups ? JSON.stringify(task.scope.groups) : null,
    task.scope.minCurrentVersion ?? null,
    task.window?.start ?? null, task.window?.end ?? null,
    task.forceUpgrade ? 1 : 0, task.releaseNote ?? null, task.status, task.createdAt
  )
  return task
}

function computeTaskStats(taskId: string): UpgradeTaskStats {
  // 每台设备按其最新一条上报判定结果
  const rows = db.prepare(`
    SELECT stage, result FROM upgrade_reports
    WHERE task_id = ? AND id IN (
      SELECT MAX(id) FROM upgrade_reports WHERE task_id = ? GROUP BY device_id
    )
  `).all(taskId, taskId) as any[]

  let successDevices = 0
  let failedDevices = 0
  let checkingDevices = 0
  for (const r of rows) {
    // install/verify 成功均视为成功（以设备最新一条上报为准）
    if ((r.stage === 'verify' || r.stage === 'install') && r.result === 'success') successDevices++
    else if (r.result === 'fail' || r.result === 'rollback') failedDevices++
    else checkingDevices++
  }
  return {
    reachedDevices: rows.length,
    successDevices,
    failedDevices,
    checkingDevices
  }
}

export function listTasksWithStats() {
  const rows = db.prepare('SELECT * FROM upgrade_tasks ORDER BY created_at DESC').all() as any[]
  return rows.map(r => ({ ...rowToTask(r), stats: computeTaskStats(r.id) }))
}

// ---------- 版本匹配 ----------

const SEMVER_PATTERN = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$/

type ParsedSemver = {
  major: number
  minor: number
  patch: number
  prerelease: string[]
}

function parseSemver(value: string): ParsedSemver | null {
  const match = SEMVER_PATTERN.exec(String(value ?? '').trim())
  if (!match) return null
  return {
    major: Number(match[1]),
    minor: Number(match[2]),
    patch: Number(match[3]),
    prerelease: match[4] ? match[4].split('.') : []
  }
}

export function isValidSemver(value: string): boolean {
  return parseSemver(value) !== null
}

export function compareSemver(a: string, b: string): number {
  const pa = parseSemver(a)
  const pb = parseSemver(b)
  if (!pa || !pb) return Number.NaN

  for (const key of ['major', 'minor', 'patch'] as const) {
    const diff = pa[key] - pb[key]
    if (diff !== 0) return diff
  }

  // 正式版高于同版本预发布版；预发布标识按 SemVer 规则逐段比较。
  if (pa.prerelease.length === 0 || pb.prerelease.length === 0) {
    return pa.prerelease.length === pb.prerelease.length ? 0 : pa.prerelease.length === 0 ? 1 : -1
  }
  for (let i = 0; i < Math.max(pa.prerelease.length, pb.prerelease.length); i++) {
    if (i >= pa.prerelease.length) return -1
    if (i >= pb.prerelease.length) return 1
    const left = pa.prerelease[i]
    const right = pb.prerelease[i]
    if (left === right) continue
    const leftNumeric = /^\d+$/.test(left)
    const rightNumeric = /^\d+$/.test(right)
    if (leftNumeric && rightNumeric) return Number(left) - Number(right)
    if (leftNumeric !== rightNumeric) return leftNumeric ? -1 : 1
    return left < right ? -1 : 1
  }
  return 0
}

export function semverLess(a: string, b: string): boolean {
  const compared = compareSemver(a, b)
  return Number.isFinite(compared) && compared < 0
}

/** 查找某终端可升级的任务（范围 + 最低版本 + 有更新），取版本最高者 */
export function findUpgradeForDevice(
  deviceId: string,
  currentVersion: string
): (Pick<UpgradeTask, 'id' | 'version' | 'packageUrl' | 'sha256' | 'size' | 'window' | 'forceUpgrade'>) | null {
  const deviceRow = db.prepare('SELECT * FROM devices WHERE device_id = ?').get(deviceId) as any
  const tasks = db.prepare(
    "SELECT * FROM upgrade_tasks WHERE status = 'active' ORDER BY created_at DESC"
  ).all() as any[]
  const now = Date.now()
  const candidates: UpgradeTask[] = []

  for (const r of tasks) {
    const task = rowToTask(r)
    // 范围匹配
    if (task.scope.type === 'deviceIds' && !task.scope.deviceIds?.includes(deviceId)) continue
    if (task.scope.type === 'groups' && !(deviceRow?.group_name && task.scope.groups?.includes(deviceRow.group_name))) continue
    // 最低版本约束：以终端本次请求携带的版本为准，避免使用过期上报值
    if (task.scope.minCurrentVersion && !isValidSemver(task.scope.minCurrentVersion)) continue
    if (task.scope.minCurrentVersion && semverLess(currentVersion, task.scope.minCurrentVersion)) continue
    // 时间窗约束：强更任务按契约允许忽略时间窗
    if (!task.forceUpgrade) {
      const start = task.window?.start ? Date.parse(task.window.start) : Number.NEGATIVE_INFINITY
      const end = task.window?.end ? Date.parse(task.window.end) : Number.POSITIVE_INFINITY
      if (!Number.isFinite(start) && task.window?.start) continue
      if (!Number.isFinite(end) && task.window?.end) continue
      if (now < start || now > end) continue
    }
    // 必须真有更新，且任务版本必须有效
    if (!isValidSemver(task.version) || !semverLess(currentVersion, task.version)) continue
    candidates.push(task)
  }

  const task = candidates.sort((a, b) => compareSemver(b.version, a.version))[0]
  if (!task) return null
  return {
    id: task.id, version: task.version, packageUrl: task.packageUrl,
    sha256: task.sha256, size: task.size, window: task.window, forceUpgrade: task.forceUpgrade
  }
}

// ---------- 升级结果上报 ----------

export function recordUpgradeReport(record: {
  deviceId: string; taskId: string; version?: string
  stage: string; result: string; message?: string
}) {
  db.prepare(`
    INSERT INTO upgrade_reports (ts, device_id, task_id, version, stage, result, message)
    VALUES (?, ?, ?, ?, ?, ?, ?)
  `).run(new Date().toISOString(), record.deviceId, record.taskId,
    record.version ?? null, record.stage, record.result, record.message ?? null)

  db.prepare(`
    DELETE FROM upgrade_reports WHERE id NOT IN (
      SELECT id FROM upgrade_reports ORDER BY id DESC LIMIT ?
    )
  `).run(UPGRADE_REPORT_LIMIT)
}

// ---------- 升级包目录 ----------

export function getPackageDir(): string {
  fs.mkdirSync(PACKAGE_DIR, { recursive: true })
  return PACKAGE_DIR
}

// ---------- nginx 任务 ----------

export interface NginxTask {
  id: string
  type: 'web' | 'config' | 'command'
  version: string
  packageUrl?: string
  sha256?: string
  size?: number
  configText?: string
  action?: 'reload' | 'restart' | 'start' | 'stop'
  scope: {
    type: 'all' | 'deviceIds' | 'groups'
    deviceIds?: string[]
    groups?: string[]
  }
  force: boolean
  status: 'active' | 'cancelled'
  createdAt: string
}

export interface NginxTaskStats {
  reachedDevices: number
  successDevices: number
  failedDevices: number
  pendingDevices: number
}

function rowToNginxTask(r: any): NginxTask {
  return {
    id: r.id,
    type: r.type,
    version: r.version,
    packageUrl: r.package_url ?? undefined,
    sha256: r.sha256 ?? undefined,
    size: r.size == null ? undefined : Number(r.size),
    configText: r.config_text ?? undefined,
    action: r.action ?? undefined,
    scope: {
      type: r.scope_type,
      deviceIds: r.scope_device_ids ? JSON.parse(r.scope_device_ids) : undefined,
      groups: r.scope_groups ? JSON.parse(r.scope_groups) : undefined
    },
    force: !!Number(r.force),
    status: r.status,
    createdAt: r.created_at
  }
}

export function createNginxTask(task: NginxTask): NginxTask {
  db.prepare(`
    INSERT INTO nginx_tasks (
      id, type, version, package_url, sha256, size, config_text, action,
      scope_type, scope_device_ids, scope_groups, force, status, created_at
    ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
  `).run(
    task.id, task.type, task.version, task.packageUrl ?? null, task.sha256 ?? null, task.size ?? null, task.configText ?? null, task.action ?? null,
    task.scope.type,
    task.scope.deviceIds ? JSON.stringify(task.scope.deviceIds) : null,
    task.scope.groups ? JSON.stringify(task.scope.groups) : null,
    task.force ? 1 : 0, task.status, task.createdAt
  )
  return task
}

function computeNginxTaskStats(taskId: string): NginxTaskStats {
  const rows = db.prepare(`
    SELECT result FROM nginx_reports
    WHERE task_id = ? AND id IN (
      SELECT MAX(id) FROM nginx_reports WHERE task_id = ? GROUP BY device_id
    )
  `).all(taskId, taskId) as any[]

  let successDevices = 0
  let failedDevices = 0
  let pendingDevices = 0
  for (const r of rows) {
    if (r.result === 'success') successDevices++
    else if (r.result === 'fail') failedDevices++
    else pendingDevices++
  }
  return {
    reachedDevices: rows.length,
    successDevices,
    failedDevices,
    pendingDevices
  }
}

export function listNginxTasksWithStats() {
  const rows = db.prepare('SELECT * FROM nginx_tasks ORDER BY created_at DESC').all() as any[]
  return rows.map(r => ({ ...rowToNginxTask(r), stats: computeNginxTaskStats(r.id) }))
}

/** 查找某终端可执行的 nginx 任务（范围匹配 + 排除已成功执行的任务；按发布时间先后执行） */
export function findNginxTaskForDevice(deviceId: string): (Pick<NginxTask, 'id' | 'type' | 'version' | 'packageUrl' | 'sha256' | 'size' | 'configText' | 'action' | 'force'> & { hasTask: true }) | null {
  const deviceRow = db.prepare('SELECT * FROM devices WHERE device_id = ?').get(deviceId) as any
  const tasks = db.prepare("SELECT * FROM nginx_tasks WHERE status = 'active' ORDER BY created_at ASC").all() as any[]

  const alreadyDone = new Set(
    (db.prepare(
      "SELECT DISTINCT task_id FROM nginx_reports WHERE device_id = ? AND result = 'success'"
    ).all(deviceId) as any[]).map(r => r.task_id)
  )

  for (const r of tasks) {
    const task = rowToNginxTask(r)
    if (alreadyDone.has(task.id)) continue
    if (task.scope.type === 'deviceIds' && !task.scope.deviceIds?.includes(deviceId)) continue
    if (task.scope.type === 'groups' && !(deviceRow?.group_name && task.scope.groups?.includes(deviceRow.group_name))) continue
    return {
      hasTask: true as const,
      id: task.id,
      type: task.type,
      version: task.version,
      packageUrl: task.packageUrl,
      sha256: task.sha256,
      size: task.size,
      configText: task.configText,
      action: task.action,
      force: task.force
    }
  }
  return null
}

export function recordNginxReport(record: {
  deviceId: string; taskId: string; type?: string
  stage: string; result: string; message?: string
}) {
  db.prepare(`
    INSERT INTO nginx_reports (ts, device_id, task_id, type, stage, result, message)
    VALUES (?, ?, ?, ?, ?, ?, ?)
  `).run(new Date().toISOString(), record.deviceId, record.taskId,
    record.type ?? null, record.stage, record.result, record.message ?? null)
}

// ---------- nginx 前端包清单 / 差异化 ----------

export function saveNginxManifest(version: string, files: Record<string, string>) {
  db.prepare(`
    INSERT INTO nginx_manifest (version, files) VALUES (?, ?)
    ON CONFLICT(version) DO UPDATE SET files = excluded.files
  `).run(version, JSON.stringify(files))
}

export function getNginxManifest(version: string): Record<string, string> | null {
  const row = db.prepare('SELECT files FROM nginx_manifest WHERE version = ?').get(version) as any
  if (!row) return null
  try { return JSON.parse(row.files) } catch { return null }
}

/** 最新已发布 web 版本（用于差异化预览基准） */
export function getNginxCurrentWebVersion(): string | null {
  const row = db.prepare(
    "SELECT version FROM nginx_tasks WHERE type = 'web' AND status = 'active' ORDER BY created_at DESC LIMIT 1"
  ).get() as any
  return row?.version ?? null
}

/** 将 /packages/xxx 形式的地址解析为本地文件；外部 URL 返回 null（无法本地计算清单） */
export function resolvePackagePath(packageUrl?: string): string | null {
  if (!packageUrl) return null
  if (!packageUrl.startsWith('/packages/')) return null
  return path.join(PACKAGE_DIR, path.basename(packageUrl))
}

/**
 * 计算 ZIP 包的逐文件 SHA-256 清单（仅依赖内置 zlib/crypto，无需第三方库）。
 * 读取中央目录定位每个文件，按需 inflate（method=8）或直读（method=0）。
 */
export function computePackageManifest(packagePath: string): Record<string, string> {
  const buf = fs.readFileSync(packagePath)
  const files: Record<string, string> = {}

  // EOCD：从末尾向前查找签名
  const EOCD = 0x06054b50
  let eocd = -1
  for (let i = buf.length - 22; i >= 0; i--) {
    if (buf.readUInt32LE(i) === EOCD) { eocd = i; break }
  }
  if (eocd < 0) throw new Error('不是有效的 ZIP 文件（缺少 EOCD）')

  const entryCount = buf.readUInt16LE(eocd + 10)
  let cdOffset = buf.readUInt32LE(eocd + 16)

  const CDH = 0x02014b50
  for (let n = 0; n < entryCount; n++) {
    if (buf.readUInt32LE(cdOffset) !== CDH) break
    const method = buf.readUInt16LE(cdOffset + 10)
    const compSize = buf.readUInt32LE(cdOffset + 20)
    const nameLen = buf.readUInt16LE(cdOffset + 28)
    const extraLen = buf.readUInt16LE(cdOffset + 30)
    const commentLen = buf.readUInt16LE(cdOffset + 32)
    const localOffset = buf.readUInt32LE(cdOffset + 42)
    const name = buf.toString('utf8', cdOffset + 46, cdOffset + 46 + nameLen)
    if (name.endsWith('/')) { cdOffset += 46 + nameLen + extraLen + commentLen; continue }

    // 跳到本地文件头，定位数据起点
    const LH = 0x04034b50
    if (buf.readUInt32LE(localOffset) !== LH) { cdOffset += 46 + nameLen + extraLen + commentLen; continue }
    const lNameLen = buf.readUInt16LE(localOffset + 26)
    const lExtraLen = buf.readUInt16LE(localOffset + 28)
    const dataStart = localOffset + 30 + lNameLen + lExtraLen
    const comp = buf.subarray(dataStart, dataStart + compSize)
    const raw = method === 0 ? comp : zlib.inflateRawSync(comp)
    files[name.replace(/\\/g, '/')] = crypto.createHash('sha256').update(raw).digest('hex')
    cdOffset += 46 + nameLen + extraLen + commentLen
  }

  return files
}

export interface NginxDiff {
  added: string[]
  changed: string[]
  removed: string[]
  addedCount: number
  changedCount: number
  removedCount: number
  currentVersion: string | null
}

/** 计算新包与当前线上版本的差异化（新增/变更/删除） */
export function diffPackageAgainstCurrent(packagePath: string): NginxDiff {
  const next = computePackageManifest(packagePath)
  const currentVersion = getNginxCurrentWebVersion()
  const prev = currentVersion ? (getNginxManifest(currentVersion) ?? {}) : {}

  const added: string[] = []
  const changed: string[] = []
  const removed: string[] = []

  for (const [name, hash] of Object.entries(next)) {
    if (!(name in prev)) added.push(name)
    else if (prev[name] !== hash) changed.push(name)
  }
  for (const name of Object.keys(prev)) {
    if (!(name in next)) removed.push(name)
  }

  return {
    added, changed, removed,
    addedCount: added.length,
    changedCount: changed.length,
    removedCount: removed.length,
    currentVersion
  }
}

// ---------- nginx 配置版本 / 任务取消 / 设备状态 ----------

/** 保存一份 nginx 配置（作为可视化编辑的基线快照） */
export function saveNginxConfig(configText: string, note?: string) {
  db.prepare('INSERT INTO nginx_config (ts, config_text, note) VALUES (?, ?, ?)')
    .run(new Date().toISOString(), configText, note ?? null)
}

/** 最近一次下发的 nginx 配置（可视化编辑的基线，优先于设备上报） */
export function getLatestNginxConfigText(): string | null {
  const row = db.prepare('SELECT config_text FROM nginx_config ORDER BY id DESC LIMIT 1').get() as any
  return row?.config_text ?? null
}

/** 取消任务（终端不再拉取；已下发但未完成的将停在取消态） */
export function cancelNginxTask(id: string): boolean {
  const res = db.prepare("UPDATE nginx_tasks SET status = 'cancelled' WHERE id = ? AND status = 'active'").run(id)
  return res.changes > 0
}

/** 某任务的设备上报明细 */
export function listNginxReportsForTask(taskId: string) {
  const rows = db.prepare(
    'SELECT ts, device_id, task_id, type, stage, result, message FROM nginx_reports WHERE task_id = ? ORDER BY id DESC LIMIT 500'
  ).all(taskId) as any[]
  return rows.map(r => ({
    ts: r.ts, deviceId: r.device_id, taskId: r.task_id, type: r.type,
    stage: r.stage, result: r.result, message: r.message
  }))
}

/**
 * 某升级任务的设备明细（每设备取最新一条，与看板「触达/成功/失败」统计口径一致）。
 * 供看板数字点击后展开设备列表使用。
 */
export function listUpgradeDeviceResults(taskId: string) {
  const rows = db.prepare(`
    SELECT r.ts, r.device_id, r.stage, r.result, r.message, d.latest_report
    FROM upgrade_reports r
    LEFT JOIN devices d ON d.device_id = r.device_id
    WHERE r.task_id = ? AND r.id IN (
      SELECT MAX(id) FROM upgrade_reports WHERE task_id = ? GROUP BY device_id
    )
    ORDER BY r.ts DESC
  `).all(taskId, taskId) as any[]

  return rows.map(r => {
    const latest = parseLatest(r.latest_report)
    let category: 'success' | 'failed' | 'pending' = 'pending'
    if ((r.stage === 'verify' || r.stage === 'install') && r.result === 'success') category = 'success'
    else if (r.result === 'fail' || r.result === 'rollback') category = 'failed'
    return {
      deviceId: r.device_id,
      deviceName: latest?.deviceName ?? '',
      ts: r.ts, stage: r.stage, result: r.result,
      message: r.message ?? '', category
    }
  })
}

/**
 * 某 nginx 任务的设备明细（每设备取最新一条，与看板统计口径一致）。
 */
export function listNginxDeviceResults(taskId: string) {
  const rows = db.prepare(`
    SELECT r.ts, r.device_id, r.type, r.stage, r.result, r.message, d.latest_report
    FROM nginx_reports r
    LEFT JOIN devices d ON d.device_id = r.device_id
    WHERE r.task_id = ? AND r.id IN (
      SELECT MAX(id) FROM nginx_reports WHERE task_id = ? GROUP BY device_id
    )
    ORDER BY r.ts DESC
  `).all(taskId, taskId) as any[]

  return rows.map(r => {
    const latest = parseLatest(r.latest_report)
    let category: 'success' | 'failed' | 'pending' = 'pending'
    if (r.result === 'success') category = 'success'
    else if (r.result === 'fail') category = 'failed'
    return {
      deviceId: r.device_id,
      deviceName: latest?.deviceName ?? '',
      ts: r.ts, type: r.type, stage: r.stage, result: r.result,
      message: r.message ?? '', category
    }
  })
}

/** 从设备最近一次状态上报中解析 nginx 模块详情（供可视化编辑预填与状态面板展示） */
export function getDeviceNginxInfo(deviceId: string): Record<string, any> | null {
  const row = db.prepare('SELECT latest_report FROM devices WHERE device_id = ?').get(deviceId) as any
  if (!row) return null
  const latest = parseLatest(row.latest_report)
  const mod = latest?.modules?.find(m => m.name === 'nginx')
  return mod ? { status: mod.status, ...(mod.detail ?? {}) } : null
}

// ---------- 系统管理任务（命令通道，与 nginx 同构） ----------

export interface SystemTask {
  id: string
  type: 'command'
  version: string
  packageUrl?: string
  sha256?: string
  size?: number
  configText?: string
  action?: 'restart-program' | 'reboot' | 'shutdown'
  scope: {
    type: 'all' | 'deviceIds' | 'groups'
    deviceIds?: string[]
    groups?: string[]
  }
  force: boolean
  status: 'active' | 'cancelled'
  createdAt: string
}

export interface SystemTaskStats {
  reachedDevices: number
  successDevices: number
  failedDevices: number
  pendingDevices: number
}

function rowToSystemTask(r: any): SystemTask {
  return {
    id: r.id,
    type: r.type,
    version: r.version,
    packageUrl: r.package_url ?? undefined,
    sha256: r.sha256 ?? undefined,
    size: r.size == null ? undefined : Number(r.size),
    configText: r.config_text ?? undefined,
    action: r.action ?? undefined,
    scope: {
      type: r.scope_type,
      deviceIds: r.scope_device_ids ? JSON.parse(r.scope_device_ids) : undefined,
      groups: r.scope_groups ? JSON.parse(r.scope_groups) : undefined
    },
    force: !!Number(r.force),
    status: r.status,
    createdAt: r.created_at
  }
}

export function createSystemTask(task: SystemTask): SystemTask {
  db.prepare(`
    INSERT INTO system_tasks (
      id, type, version, package_url, sha256, size, config_text, action,
      scope_type, scope_device_ids, scope_groups, force, status, created_at
    ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
  `).run(
    task.id, task.type, task.version, task.packageUrl ?? null, task.sha256 ?? null, task.size ?? null, task.configText ?? null, task.action ?? null,
    task.scope.type,
    task.scope.deviceIds ? JSON.stringify(task.scope.deviceIds) : null,
    task.scope.groups ? JSON.stringify(task.scope.groups) : null,
    task.force ? 1 : 0, task.status, task.createdAt
  )
  return task
}

/** 统计口径同 nginx：每台设备按其最新一条上报判定结果（success / fail / 其余为进行中） */
function computeSystemTaskStats(taskId: string): SystemTaskStats {
  const rows = db.prepare(`
    SELECT result FROM system_reports
    WHERE task_id = ? AND id IN (
      SELECT MAX(id) FROM system_reports WHERE task_id = ? GROUP BY device_id
    )
  `).all(taskId, taskId) as any[]

  let successDevices = 0
  let failedDevices = 0
  let pendingDevices = 0
  for (const r of rows) {
    if (r.result === 'success') successDevices++
    else if (r.result === 'fail') failedDevices++
    else pendingDevices++
  }
  return {
    reachedDevices: rows.length,
    successDevices,
    failedDevices,
    pendingDevices
  }
}

export function listSystemTasksWithStats() {
  const rows = db.prepare('SELECT * FROM system_tasks ORDER BY created_at DESC').all() as any[]
  return rows.map(r => ({ ...rowToSystemTask(r), stats: computeSystemTaskStats(r.id) }))
}

/**
 * 查找某终端可执行的系统命令任务（范围匹配）。
 * 差异点：除排除已 success 的任务外，还必须排除存在 pending 上报的任务，
 * 否则 reboot/shutdown 任务会在终端重新启动后被反复命中，形成重启死循环。
 * 按发布时间先后执行，与 findNginxTaskForDevice 一致。
 */
export function findSystemTaskForDevice(deviceId: string): (Pick<SystemTask, 'id' | 'type' | 'version' | 'packageUrl' | 'sha256' | 'size' | 'configText' | 'action' | 'force'> & { hasTask: true }) | null {
  const deviceRow = db.prepare('SELECT * FROM devices WHERE device_id = ?').get(deviceId) as any
  const tasks = db.prepare(`
    SELECT * FROM system_tasks
    WHERE status = 'active'
      AND NOT EXISTS (
        SELECT 1 FROM system_reports r
        WHERE r.task_id = system_tasks.id AND r.device_id = ? AND r.result IN ('success', 'pending')
      )
    ORDER BY created_at ASC
  `).all(deviceId) as any[]

  for (const r of tasks) {
    const task = rowToSystemTask(r)
    if (task.scope.type === 'deviceIds' && !task.scope.deviceIds?.includes(deviceId)) continue
    if (task.scope.type === 'groups' && !(deviceRow?.group_name && task.scope.groups?.includes(deviceRow.group_name))) continue
    return {
      hasTask: true as const,
      id: task.id,
      type: task.type,
      version: task.version,
      packageUrl: task.packageUrl,
      sha256: task.sha256,
      size: task.size,
      configText: task.configText,
      action: task.action,
      force: task.force
    }
  }
  return null
}

export function recordSystemReport(record: {
  deviceId: string; taskId: string; type?: string
  stage: string; result: string; message?: string
}) {
  db.prepare(`
    INSERT INTO system_reports (ts, device_id, task_id, type, stage, result, message)
    VALUES (?, ?, ?, ?, ?, ?, ?)
  `).run(new Date().toISOString(), record.deviceId, record.taskId,
    record.type ?? null, record.stage, record.result, record.message ?? null)
}

/** 取消任务（终端不再拉取；已下发但未完成的将停在取消态） */
export function cancelSystemTask(id: string): boolean {
  const res = db.prepare("UPDATE system_tasks SET status = 'cancelled' WHERE id = ? AND status = 'active'").run(id)
  return res.changes > 0
}

/** 某系统任务的设备上报明细（全部记录，按时间倒序） */
export function listSystemReportsForTask(taskId: string) {
  const rows = db.prepare(
    'SELECT ts, device_id, task_id, type, stage, result, message FROM system_reports WHERE task_id = ? ORDER BY id DESC LIMIT 500'
  ).all(taskId) as any[]
  return rows.map(r => ({
    ts: r.ts, deviceId: r.device_id, taskId: r.task_id, type: r.type,
    stage: r.stage, result: r.result, message: r.message
  }))
}

/**
 * 某系统任务的设备明细（每设备取最新一条，与看板统计口径一致）。
 * 供看板「触达/成功/失败」数字点击后展开设备列表使用。
 */
export function listSystemDeviceResults(taskId: string) {
  const rows = db.prepare(`
    SELECT r.ts, r.device_id, r.type, r.stage, r.result, r.message, d.latest_report
    FROM system_reports r
    LEFT JOIN devices d ON d.device_id = r.device_id
    WHERE r.task_id = ? AND r.id IN (
      SELECT MAX(id) FROM system_reports WHERE task_id = ? GROUP BY device_id
    )
    ORDER BY r.ts DESC
  `).all(taskId, taskId) as any[]

  return rows.map(r => {
    const latest = parseLatest(r.latest_report)
    let category: 'success' | 'failed' | 'pending' = 'pending'
    if (r.result === 'success') category = 'success'
    else if (r.result === 'fail') category = 'failed'
    return {
      deviceId: r.device_id,
      deviceName: latest?.deviceName ?? '',
      ts: r.ts, type: r.type, stage: r.stage, result: r.result,
      message: r.message ?? '', category
    }
  })
}

/** 从设备最近一次状态上报中解析系统管理模块详情（模块名 sysmgr，供状态面板展示） */
export function getDeviceSystemStatus(deviceId: string): Record<string, any> | null {
  const row = db.prepare('SELECT latest_report FROM devices WHERE device_id = ?').get(deviceId) as any
  if (!row) return null
  const latest = parseLatest(row.latest_report)
  const mod = latest?.modules?.find(m => m.name === 'sysmgr')
  return mod ? { status: mod.status, ...(mod.detail ?? {}) } : null
}

// ---------- 终端配置下发（全局默认 + 按设备覆盖） ----------

export type TerminalConfigScope = 'global' | 'device'

function safeParseJson(text: string): any {
  try {
    return JSON.parse(text)
  } catch {
    return null
  }
}

/** 当前配置版本号（任一配置项增/改/删都会自增，终端据此判断是否需要重新拉取） */
export function getConfigVersion(): number {
  const now = new Date().toISOString()
  db.prepare('INSERT INTO config_meta (id, version, updated_at) VALUES (1, 0, ?) ON CONFLICT(id) DO NOTHING').run(now)
  const row = db.prepare('SELECT version FROM config_meta WHERE id = 1').get() as any
  return row?.version ?? 0
}

/** 配置版本号自增并返回新值 */
export function bumpConfigVersion(): number {
  getConfigVersion()
  db.prepare('UPDATE config_meta SET version = version + 1, updated_at = ? WHERE id = 1')
    .run(new Date().toISOString())
  return getConfigVersion()
}

/** 全局默认配置项（key → 值） */
export function listGlobalConfig(): Record<string, any> {
  const rows = db.prepare('SELECT key, value FROM config_settings').all() as any[]
  const result: Record<string, any> = {}
  for (const r of rows) result[r.key] = safeParseJson(r.value)
  return result
}

/** 各设备的覆盖项（deviceId → { key: 值 }） */
export function listDeviceConfigAll(): Record<string, Record<string, any>> {
  const rows = db.prepare('SELECT device_id, key, value FROM device_config_settings').all() as any[]
  const result: Record<string, Record<string, any>> = {}
  for (const r of rows) {
    if (!result[r.device_id]) result[r.device_id] = {}
    result[r.device_id][r.key] = safeParseJson(r.value)
  }
  return result
}

/**
 * 某设备的有效配置（终端拉取用）：设备覆盖 > 全局默认；
 * plugin.* 键拆分为 pluginItems 嵌套结构（{ nginx: { enabled: true } }）。
 */
export function getEffectiveConfigForDevice(deviceId: string) {
  const merged: Record<string, any> = { ...listGlobalConfig() }

  if (deviceId) {
    const rows = db.prepare('SELECT key, value FROM device_config_settings WHERE device_id = ?').all(deviceId) as any[]
    for (const r of rows) merged[r.key] = safeParseJson(r.value)
  }

  const items: Record<string, any> = {}
  const pluginItems: Record<string, Record<string, any>> = {}
  for (const [key, value] of Object.entries(merged)) {
    if (key.startsWith('plugin.')) {
      const parts = key.split('.')
      const pluginId = parts[1]
      const prop = parts.slice(2).join('.')
      if (!pluginId || !prop) continue
      if (!pluginItems[pluginId]) pluginItems[pluginId] = {}
      pluginItems[pluginId][prop] = value
    } else {
      items[key] = value
    }
  }

  return { version: getConfigVersion(), items, pluginItems }
}

/** 写入一条配置项（scope=device 时需传 deviceId），返回新的配置版本号 */
export function setConfig(scope: TerminalConfigScope, deviceId: string, key: string, value: any): number {
  const now = new Date().toISOString()
  if (scope === 'device') {
    db.prepare(`
      INSERT INTO device_config_settings (device_id, key, value, updated_at) VALUES (?, ?, ?, ?)
      ON CONFLICT(device_id, key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at
    `).run(deviceId, key, JSON.stringify(value), now)
  } else {
    db.prepare(`
      INSERT INTO config_settings (key, value, updated_at) VALUES (?, ?, ?)
      ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at
    `).run(key, JSON.stringify(value), now)
  }
  return bumpConfigVersion()
}

/**
 * 批量写入配置项（供「总的下发」使用）：一个事务内完成全部 upsert，最后只自增一次版本号，
 * 避免逐条写入时终端拉取到中间版本。entries 需已通过 configSchema.validateValue 校验。
 */
export function setConfigBatch(scope: TerminalConfigScope, deviceId: string, entries: Record<string, any>): number {
  const keys = Object.keys(entries ?? {})
  if (keys.length === 0) return getConfigVersion()

  const now = new Date().toISOString()
  const globalStmt = db.prepare(`
    INSERT INTO config_settings (key, value, updated_at) VALUES (?, ?, ?)
    ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at
  `)
  const deviceStmt = db.prepare(`
    INSERT INTO device_config_settings (device_id, key, value, updated_at) VALUES (?, ?, ?, ?)
    ON CONFLICT(device_id, key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at
  `)

  db.exec('BEGIN')
  try {
    for (const key of keys) {
      const value = JSON.stringify(entries[key])
      if (scope === 'device') deviceStmt.run(deviceId, key, value, now)
      else globalStmt.run(key, value, now)
    }
    db.exec('COMMIT')
  } catch (err) {
    try { db.exec('ROLLBACK') } catch { /* 回滚失败不掩盖原始错误 */ }
    throw err
  }
  return bumpConfigVersion()
}

/** 删除一条配置项（删除后终端回落为本地配置或更外层的值），返回新的配置版本号 */
export function deleteConfig(scope: TerminalConfigScope, deviceId: string, key: string): number {
  if (scope === 'device') {
    db.prepare('DELETE FROM device_config_settings WHERE device_id = ? AND key = ?').run(deviceId, key)
  } else {
    db.prepare('DELETE FROM config_settings WHERE key = ?').run(key)
  }
  return bumpConfigVersion()
}

// ---------- 后台操作日志（审计） ----------

// 建表内联在此处（仅新增表、不动既有 schema 块；CREATE IF NOT EXISTS 幂等，HMR/重启安全）
db.exec(`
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
`)

export interface AdminOpLogEntry {
  method: string
  path: string
  action: string
  target?: string
  summary?: string
  ok: boolean
  statusCode: number
  ip?: string
  durationMs?: number
}

/** 追加一条后台操作日志；写入失败静默吞掉，**审计绝不能影响业务** */
export function recordAdminOperation(entry: AdminOpLogEntry): void {
  try {
    db.prepare(`
      INSERT INTO admin_op_logs (ts, method, path, action, target, summary, ok, status_code, ip, duration_ms)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
    `).run(
      new Date().toISOString(),
      String(entry.method ?? ''),
      String(entry.path ?? ''),
      String(entry.action ?? ''),
      String(entry.target ?? ''),
      String(entry.summary ?? ''),
      entry.ok ? 1 : 0,
      Number(entry.statusCode ?? 0),
      String(entry.ip ?? ''),
      Number(entry.durationMs ?? 0)
    )
  } catch {
    // 忽略：审计写入失败不得影响业务
  }
}

/** 操作日志分页查询（时间倒序）；keyword 模糊匹配 action/target/path/summary/ip */
export function listAdminOperationLogs(opts: {
  page?: number
  pageSize?: number
  action?: string
  ok?: string
  keyword?: string
}) {
  const page = Math.max(1, Number(opts.page ?? 1) || 1)
  const pageSize = Math.min(200, Math.max(1, Number(opts.pageSize ?? 20) || 20))

  const where: string[] = []
  const params: any[] = []
  if (opts.action) {
    where.push('action = ?')
    params.push(String(opts.action))
  }
  if (opts.ok === 'true' || opts.ok === 'false') {
    where.push('ok = ?')
    params.push(opts.ok === 'true' ? 1 : 0)
  }
  const kw = String(opts.keyword ?? '').trim()
  if (kw) {
    where.push('(action LIKE ? OR target LIKE ? OR path LIKE ? OR summary LIKE ? OR ip LIKE ?)')
    const like = `%${kw}%`
    params.push(like, like, like, like, like)
  }
  const whereSql = where.length ? `WHERE ${where.join(' AND ')}` : ''

  const total = Number((db.prepare(`SELECT COUNT(*) AS c FROM admin_op_logs ${whereSql}`).get(...params) as any)?.c ?? 0)
  const rows = db.prepare(
    `SELECT * FROM admin_op_logs ${whereSql} ORDER BY id DESC LIMIT ? OFFSET ?`
  ).all(...params, pageSize, (page - 1) * pageSize) as any[]

  return {
    total,
    page,
    pageSize,
    items: rows.map(r => ({
      id: r.id,
      ts: r.ts,
      method: r.method,
      path: r.path,
      action: r.action,
      target: r.target,
      summary: r.summary,
      ok: !!r.ok,
      statusCode: r.status_code,
      ip: r.ip,
      durationMs: r.duration_ms
    }))
  }
}

/** 清理操作日志：beforeDays<=0 清空全部，否则删除该天数之前的记录；返回删除条数 */
export function clearAdminOperationLogs(beforeDays: number): number {
  const days = Number(beforeDays) || 0
  const res = days > 0
    ? db.prepare('DELETE FROM admin_op_logs WHERE ts < ?').run(new Date(Date.now() - days * 86400000).toISOString())
    : db.prepare('DELETE FROM admin_op_logs').run()
  return Number((res as any)?.changes ?? 0)
}

/** 出现过的动作类型（供筛选下拉） */
export function listAdminOperationActions(): string[] {
  const rows = db.prepare("SELECT DISTINCT action FROM admin_op_logs WHERE action <> '' ORDER BY action").all() as any[]
  return rows.map(r => String(r.action))
}

// ---------- 运行日志采集（任务下发 + 终端上传） ----------
// 类型白名单由终端侧 LogCatalog 定义并随清单回传（含中文名），后台不重复维护类型表

db.exec(`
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
`)

function newLogTaskId(): string {
  return 'LG' + Date.now().toString().slice(-9) + Math.floor(Math.random() * 100).toString().padStart(2, '0')
}

/** 创建日志采集任务（后台 → 终端）；kind=file 时必须给出 type+fileName */
export function createLogTask(deviceId: string, kind: string, type: string | null, fileName: string | null): string {
  const id = newLogTaskId()
  db.prepare(`
    INSERT INTO log_tasks (id, device_id, kind, type, file_name, status, created_at)
    VALUES (?, ?, ?, ?, ?, 'pending', ?)
  `).run(id, deviceId, kind, type, fileName, new Date().toISOString())
  return id
}

/**
 * 终端拉取待办任务并**原子置为 dispatched**（避免每 20s 轮询重复投递同一任务）。
 * 只返回该设备自己的任务；limit 控制单次批量。
 */
export function takeDispatchedLogTasks(deviceId: string, limit = 5) {
  const rows = db.prepare(
    // 字段名与终端侧契约一致：终端读的是 file（不是 fileName）
    `SELECT id, kind, type, file_name AS file FROM log_tasks
     WHERE device_id = ? AND status = 'pending' ORDER BY created_at ASC LIMIT ?`
  ).all(deviceId, limit) as any[]
  if (rows.length === 0) return []

  const now = new Date().toISOString()
  const upd = db.prepare(`UPDATE log_tasks SET status = 'dispatched', updated_at = ? WHERE id = ? AND status = 'pending'`)
  for (const r of rows) upd.run(now, r.id)
  return rows
}

/** 终端回传结果：**只允许该任务归属的设备写入**（device_id 必须匹配） */
export function completeLogTask(id: string, deviceId: string, ok: boolean, payload: string, message: string): boolean {
  const res = db.prepare(`
    UPDATE log_tasks SET status = ?, payload = ?, message = ?, updated_at = ?
    WHERE id = ? AND device_id = ?
  `).run(ok ? 'done' : 'failed', payload ?? '', String(message ?? '').slice(0, 2000), new Date().toISOString(), id, deviceId)
  return Number((res as any)?.changes ?? 0) > 0
}

/** 查询任务（供后台页面轮询结果） */
export function getLogTask(id: string) {
  const r = db.prepare(`SELECT * FROM log_tasks WHERE id = ?`).get(id) as any
  if (!r) return null
  return {
    id: r.id,
    deviceId: r.device_id,
    kind: r.kind,
    type: r.type,
    fileName: r.file_name,
    status: r.status,
    payload: r.payload,
    message: r.message,
    createdAt: r.created_at,
    updatedAt: r.updated_at
  }
}

/** 清理旧的日志采集任务（默认保留最近 200 条） */
export function trimLogTasks(keep = 200): number {
  const res = db.prepare(
    `DELETE FROM log_tasks WHERE id NOT IN (SELECT id FROM log_tasks ORDER BY id DESC LIMIT ?)`
  ).run(keep)
  return Number((res as any)?.changes ?? 0)
}
