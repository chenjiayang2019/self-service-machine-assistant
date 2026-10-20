/**
 * 设备与状态上报：设备列表/详情/历史、分组、在线判定。
 */
import { db, REPORT_HISTORY_LIMIT } from './store-db'
import { setDeviceGroups } from './store-groups'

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
  /** 主分组（兼容旧字段；= groups[0]，可能为空串） */
  group: string
  /** 完整分组归属（device_group_members ∪ devices.group_name）。页面渲染分组标签一律用这个 */
  groups: string[]
  deletedAt: string | null
  firstSeen: string
  lastSeen: string
  online: boolean
  system: Record<string, any>
  modules: ReportModuleStatus[]
  reportCount: number
}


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

export function parseLatest(raw: string | null | undefined): StatusReportPayload | null {
  try {
    return raw ? JSON.parse(raw) : null
  } catch {
    return null
  }
}

export function isDeviceOnline(lastSeen: string): boolean {
  return Date.now() - new Date(lastSeen).getTime() < 3 * 60_000
}

/**
 * 一次性取出全量「设备 → 分组集合」映射（两条 SQL，替代逐台 memberGroups 的 N+1）。
 * listDevices 被 /api/admin/devices、/nginx/status、/system/status 共用，
 * 设备一多（>几百台）逐台两条查询会明显拖慢这些接口。
 * 并集语义与 memberGroups 保持一致：成员表 ∪ 遗留 group_name，按名排序去重。
 */
function buildGroupsByDevice(): Map<string, string[]> {
  const map = new Map<string, Set<string>>()
  const add = (deviceId: string, group: string) => {
    if (!group) return
    let set = map.get(deviceId)
    if (!set) { set = new Set(); map.set(deviceId, set) }
    set.add(group)
  }

  try {
    const members = db.prepare('SELECT device_id, group_name FROM device_group_members').all() as any[]
    for (const m of members) add(String(m.device_id), String(m.group_name ?? ''))
  } catch {
    // 表未建（迁移前）：跳过，仅用遗留 group_name
  }

  const legacy = db.prepare("SELECT device_id, group_name FROM devices WHERE group_name IS NOT NULL AND group_name <> ''").all() as any[]
  for (const d of legacy) add(String(d.device_id), String(d.group_name))

  const result = new Map<string, string[]>()
  for (const [deviceId, set] of map) result.set(deviceId, Array.from(set).sort())
  return result
}

export function listDevices(includeDeleted = false): DeviceView[] {
  const rows = db.prepare(`
    SELECT d.device_id, d.first_seen, d.last_seen, d.app_version, d.group_name, d.latest_report, d.deleted_at,
           (SELECT COUNT(*) FROM device_reports r WHERE r.device_id = d.device_id) AS report_count
    FROM devices d
    ${includeDeleted ? '' : 'WHERE d.deleted_at IS NULL'}
    ORDER BY d.last_seen DESC
  `).all() as any[]

  const groupsByDevice = buildGroupsByDevice()

  return rows.map(r => {
    const latest = parseLatest(r.latest_report)
    return {
      deviceId: r.device_id,
      deviceName: latest?.deviceName ?? '',
      appVersion: r.app_version,
      group: r.group_name,
      groups: groupsByDevice.get(r.device_id) ?? [],
      deletedAt: r.deleted_at ?? null,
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

/**
 * 设置单台设备的分组（设备详情页 / PATCH 接口的入口）。
 *
 * 必须**同时**改成员表与主分组：只写 `devices.group_name` 会留下旧成员行，
 * 而读取是「成员表 ∪ group_name」并集 ⇒ 改到 B 之后设备仍显示在 A，
 * 且 A 组删不掉、按 A 组下发仍会命中它。
 */
export function updateDeviceGroup(deviceId: string, group: string): boolean {
  const exists = db.prepare('SELECT device_id FROM devices WHERE device_id = ?').get(deviceId)
  if (!exists) return false
  const g = String(group ?? '').trim()
  setDeviceGroups(deviceId, g ? [g] : [])
  return true
}

// 批量设置分组（按 deviceId 列表）
/**
 * 逻辑删除设备：只写 deleted_at，**不删除任何行**（设备上报历史、升级记录都保留）。
 * 终端继续上报也不会复活（上报 upsert 不碰 deleted_at），需要恢复走 restoreDevices。
 */
export function softDeleteDevices(deviceIds: string[]): number {
  const stmt = db.prepare('UPDATE devices SET deleted_at = ? WHERE device_id = ? AND deleted_at IS NULL')
  const now = new Date().toISOString()
  let n = 0
  // node:sqlite 的 changes 是 number | bigint（大表时可能走 bigint），统一转 number
  for (const id of deviceIds.filter(Boolean)) n += Number(stmt.run(now, id).changes)
  return n
}

/** 恢复逻辑删除的设备（只清 deleted_at） */
export function restoreDevices(deviceIds: string[]): number {
  const stmt = db.prepare('UPDATE devices SET deleted_at = NULL WHERE device_id = ? AND deleted_at IS NOT NULL')
  let n = 0
  for (const id of deviceIds.filter(Boolean)) n += Number(stmt.run(id).changes)
  return n
}

/**
 * 批量设置分组（设备台账勾选后一键归入 / 移出）。
 * 与单台走同一条写入路径，避免两套语义；每台各自一个事务（setDeviceGroups 内部管理），
 * 批量规模是「一页勾选」量级，不做外层事务换取实现简单与 fail-safe。
 */
export function bulkSetGroup(deviceIds: string[], group: string): number {
  const g = String(group ?? '').trim()
  let n = 0
  for (const id of deviceIds.filter(Boolean)) {
    if (updateDeviceGroup(id, g)) n++
  }
  return n
}

// 已存在的非空分组名（供发布升级时选择）
// 分组名全集请用 /api/admin/devices/groups（成员表 ∪ group_name）；
// 这里原先的 listGroups() 只读 devices.group_name，会漏掉仅存在于成员表的分组，已删除。
