/**
 * nginx 插件：任务、报告、前端包清单与差异化、配置版本。
 */
import fs from 'node:fs'
import { isTaskCompleted } from './task-protocol'
import path from 'node:path'
import crypto from 'node:crypto'
import zlib from 'node:zlib'
import { db, PACKAGE_DIR, getPackageDir } from './store-db'
import { parseLatest } from './store-devices'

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
  status: 'active' | 'cancelled' | 'success'
  createdAt: string
}

export interface NginxTaskStats {
  /** 范围内应执行该任务的终端数（按任务 scope 统计） */
  targetDevices: number
  /** 已有任意回执的终端数（拉到了并至少上报过一次） */
  reachedDevices: number
  /**
   * 应执行但**完全没有回执**的终端数 = target − reached。
   * 这一项专门用来区分两种此前无法区分的情况：
   *   「终端根本没拉到任务」 与 「拉到了但结果上报丢了」 —— 两者在旧看板上都表现为 0。
   */
  unreachedDevices: number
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

/**
 * 按任务 scope 统计「应执行该任务的终端数」。
 *
 * 口径与 findNginxTaskForDevice 保持一致（all / deviceIds / groups 三种），
 * 否则看板上的「未回执」会和「终端到底会不会拉到」对不上。
 */
function countNginxTargets(taskId: string): number {
  const row = db.prepare('SELECT * FROM nginx_tasks WHERE id = ?').get(taskId) as any
  if (!row) return 0

  const count = (sql: string, ...args: any[]) =>
    Number((db.prepare(sql).get(...args) as any)?.c ?? 0)

  if (row.scope_type === 'all') {
    return count('SELECT COUNT(*) c FROM devices')
  }

  if (row.scope_type === 'deviceIds') {
    const ids: string[] = row.scope_device_ids ? JSON.parse(row.scope_device_ids) : []
    if (!ids.length) return 0
    const placeholders = ids.map(() => '?').join(',')
    return count(`SELECT COUNT(*) c FROM devices WHERE device_id IN (${placeholders})`, ...ids)
  }

  if (row.scope_type === 'groups') {
    const groups: string[] = row.scope_groups ? JSON.parse(row.scope_groups) : []
    if (!groups.length) return 0
    const placeholders = groups.map(() => '?').join(',')
    return count(`SELECT COUNT(*) c FROM devices WHERE group_name IN (${placeholders})`, ...groups)
  }

  return 0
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

  const targetDevices = countNginxTargets(taskId)
  return {
    targetDevices,
    reachedDevices: rows.length,
    unreachedDevices: Math.max(0, targetDevices - rows.length),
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

/**
 * 终态收敛：作用域为 deviceIds 的任务，所有目标设备都上报过成功（install/command success）时置为 success。
 * 实测问题：前端任务执行完仍停在 active，页面看着像"还在下发"（与升级任务是同一类问题）。
 * all / groups 无法可靠算出目标总数，保持 active。
 */
function convergeNginxTaskIfAllSucceeded(taskId: string) {
  const task = db.prepare('SELECT scope_type, scope_device_ids, status FROM nginx_tasks WHERE id = ?').get(taskId) as any
  if (!task || task.status !== 'active' || task.scope_type !== 'deviceIds' || !task.scope_device_ids) return

  let targets: string[] = []
  try { targets = JSON.parse(task.scope_device_ids) || [] } catch { return }
  if (targets.length === 0) return

  const rows = db.prepare('SELECT device_id, stage, result FROM nginx_reports WHERE task_id = ?').all(taskId) as any[]
  const done = new Set(rows.filter(r => isTaskCompleted('nginx', r.stage, r.result)).map(r => r.device_id))

  if (targets.every(t => done.has(t))) {
    db.prepare("UPDATE nginx_tasks SET status = 'success' WHERE id = ? AND status = 'active'").run(taskId)
  }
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

  // 成功回执到达 ⇒ 检查该任务是否已全部完成，完成则收敛为 success（否则永远停在 active）
  if (isTaskCompleted('nginx', record.stage, record.result)) {
    convergeNginxTaskIfAllSucceeded(record.taskId)
  }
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
