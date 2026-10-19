/**
 * 系统管理命令任务：创建/查询/结果上报/设备状态。
 */
import { db } from './store-db'
import { isTaskCompleted } from './task-protocol'
import { parseLatest } from './store-devices'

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
  status: 'active' | 'cancelled' | 'success'
  createdAt: string
}

export interface SystemTaskStats {
  /** 范围内应执行该任务的终端数 */
  targetDevices: number
  /** 已有任意回执的终端数 */
  reachedDevices: number
  /** 应执行但完全没有回执的终端数（区分「没拉到」与「拉了但上报丢失」） */
  unreachedDevices: number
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
/** 按任务 scope 统计应执行的终端数（口径与 findSystemTaskForDevice 一致） */
function countSystemTargets(taskId: string): number {
  const row = db.prepare('SELECT * FROM system_tasks WHERE id = ?').get(taskId) as any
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

  const targetDevices = countSystemTargets(taskId)
  return {
    targetDevices,
    reachedDevices: rows.length,
    unreachedDevices: Math.max(0, targetDevices - rows.length),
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

/**
 * 终态收敛：作用域为 deviceIds 的任务，所有目标设备都上报过 verify/success 时置为 success。
 * 系统命令的成功阶段是 **verify**（终端重启/开机后 ProcessPendingVerification 补报），与升级(verify/install)、
 * 前端(install/command) 都不同——照抄会永远不触发。all / groups 算不出可靠总数，保持 active。
 */
function convergeSystemTaskIfAllSucceeded(taskId: string) {
  const task = db.prepare('SELECT scope_type, scope_device_ids, status FROM system_tasks WHERE id = ?').get(taskId) as any
  if (!task || task.status !== 'active' || task.scope_type !== 'deviceIds' || !task.scope_device_ids) return

  let targets: string[] = []
  try { targets = JSON.parse(task.scope_device_ids) || [] } catch { return }
  if (targets.length === 0) return

  const rows = db.prepare('SELECT device_id, stage, result FROM system_reports WHERE task_id = ?').all(taskId) as any[]
  const done = new Set(rows.filter(r => isTaskCompleted('system', r.stage, r.result)).map(r => r.device_id))

  if (targets.every(t => done.has(t))) {
    db.prepare("UPDATE system_tasks SET status = 'success' WHERE id = ? AND status = 'active'").run(taskId)
  }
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

  // 成功回执（重启后补报的 verify/success）到达 ⇒ 检查是否全部目标完成
  if (isTaskCompleted('system', record.stage, record.result)) {
    convergeSystemTaskIfAllSucceeded(record.taskId)
  }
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
