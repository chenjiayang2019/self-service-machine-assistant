/**
 * 远程升级：任务创建/查询、版本匹配、结果上报。
 */
import fs from 'node:fs'
import { isTaskCompleted } from './task-protocol'
import { db, UPGRADE_REPORT_LIMIT, getPackageDir } from './store-db'
import { isDeviceInAnyGroup } from './store-groups'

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
  status: 'active' | 'cancelled' | 'success'
  createdAt: string
}

export interface UpgradeTaskStats {
  reachedDevices: number
  successDevices: number
  failedDevices: number
  checkingDevices: number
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

/**
 * 取消升级任务：置为 cancelled，终端不再拉取。
 * 只有 active 可取消（成功/已取消的再取消返回 false）。
 * 存在理由：升级任务原先没有任何撤销入口，验证时产生的任务只能直接改库才能清掉。
 */
export function cancelUpgradeTask(id: string): boolean {
  const info = db.prepare("UPDATE upgrade_tasks SET status = 'cancelled' WHERE id = ? AND status = 'active'").run(id)
  return Number((info as any).changes ?? 0) > 0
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
  // 不再预读设备行：groups 匹配改走 isDeviceInAnyGroup（成员表 ∪ 主分组），省掉每次轮询的一次查询
  const tasks = db.prepare(
    "SELECT * FROM upgrade_tasks WHERE status = 'active' ORDER BY created_at DESC"
  ).all() as any[]
  const now = Date.now()
  const candidates: UpgradeTask[] = []

  for (const r of tasks) {
    const task = rowToTask(r)
    // 范围匹配（groups 走「成员表 ∪ 主分组」并集：多分组设备的非主分组同样要命中）
    if (task.scope.type === 'deviceIds' && !task.scope.deviceIds?.includes(deviceId)) continue
    if (task.scope.type === 'groups' && !isDeviceInAnyGroup(deviceId, task.scope.groups ?? [])) continue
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

/**
 * 终态收敛：作用域为 deviceIds 的任务，当所有目标设备都上报过成功（verify/install success）时置为 success。
 * 实测问题：升级成功后任务永远停在 active，页面看着像"还在升级"。
 * all / groups 无法可靠算出目标总数，保持 active（页面已有「成功 N 台」统计可看）。
 */
function convergeTaskIfAllSucceeded(taskId: string) {
  const task = db.prepare('SELECT scope_type, scope_device_ids, status FROM upgrade_tasks WHERE id = ?').get(taskId) as any
  if (!task || task.status !== 'active' || task.scope_type !== 'deviceIds' || !task.scope_device_ids) return

  let targets: string[] = []
  try { targets = JSON.parse(task.scope_device_ids) || [] } catch { return }
  if (targets.length === 0) return

  const rows = db.prepare('SELECT device_id, stage, result FROM upgrade_reports WHERE task_id = ?').all(taskId) as any[]
  const done = new Set(rows.filter(r => isTaskCompleted('upgrade', r.stage, r.result)).map(r => r.device_id))

  if (targets.every(t => done.has(t))) {
    db.prepare("UPDATE upgrade_tasks SET status = 'success' WHERE id = ? AND status = 'active'").run(taskId)
  }
}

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

  // 成功回执到达 ⇒ 检查该任务是否已全部完成，完成则收敛为 success（否则永远停在 active）
  if (isTaskCompleted('upgrade', record.stage, record.result)) {
    convergeTaskIfAllSucceeded(record.taskId)
  }
}
