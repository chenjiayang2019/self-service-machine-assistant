import { DatabaseSync } from 'node:sqlite'
import fs from 'node:fs'
import path from 'node:path'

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
  appVersion?: string
  timestamp: string
  seq: number
  system?: Record<string, any>
  modules?: ReportModuleStatus[]
}

export interface DeviceView {
  deviceId: string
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
  `)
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
  return {
    deviceId: row.device_id,
    appVersion: row.app_version,
    group: row.group_name,
    firstSeen: row.first_seen,
    lastSeen: row.last_seen,
    online: isDeviceOnline(row.last_seen),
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
