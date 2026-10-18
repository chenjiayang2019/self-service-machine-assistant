/**
 * 运行日志采集任务：下发、领取、回传、裁剪。
 */
import { db } from './store-db'

// ---------- 运行日志采集（任务下发 + 终端上传） ----------
// 类型白名单由终端侧 LogCatalog 定义并随清单回传（含中文名），后台不重复维护类型表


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
