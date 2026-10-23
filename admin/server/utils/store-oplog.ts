/**
 * 后台操作日志（审计）。
 */
import { db } from './store-db'

// ---------- 后台操作日志（审计） ----------

// 建表内联在此处（仅新增表、不动既有 schema 块；CREATE IF NOT EXISTS 幂等，HMR/重启安全）

export interface AdminOpLogEntry {
  method: string
  path: string
  action: string
  target?: string
  summary?: string
  /** 操作者：master-key / 账号用户名 / readonly-token（迁移 v7 起） */
  actor?: string
  ok: boolean
  statusCode: number
  ip?: string
  durationMs?: number
}

/** 追加一条后台操作日志；写入失败静默吞掉，**审计绝不能影响业务** */
export function recordAdminOperation(entry: AdminOpLogEntry): void {
  try {
    db.prepare(`
      INSERT INTO admin_op_logs (ts, method, path, action, target, summary, actor, ok, status_code, ip, duration_ms)
      VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
    `).run(
      new Date().toISOString(),
      String(entry.method ?? ''),
      String(entry.path ?? ''),
      String(entry.action ?? ''),
      String(entry.target ?? ''),
      String(entry.summary ?? ''),
      String(entry.actor ?? ''),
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
    where.push('(action LIKE ? OR target LIKE ? OR path LIKE ? OR summary LIKE ? OR ip LIKE ? OR actor LIKE ?)')
    const like = `%${kw}%`
    params.push(like, like, like, like, like, like)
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
      actor: r.actor,
      ok: !!r.ok,
      statusCode: r.status_code,
      ip: r.ip,
      durationMs: r.duration_ms
    }))
  }
}

/**
 * 清理操作日志：beforeDays=0 清空全部，>0 删除该天数之前的记录；返回删除条数。
 *
 * 非法值（NaN / 负数 / Infinity）**一律不删**并返回 0 —— 宁可什么都不做，也不要把审计日志
 * 整表清掉。调用方（/api/admin/oplog/clear）已在边界上做了 400 校验，这里是第二道防线：
 * `Number(NaN) || 0` 这种写法会把拼错的天数悄悄变成「清空全部」。
 */
export function clearAdminOperationLogs(beforeDays: number): number {
  const days = Number(beforeDays)
  if (!Number.isFinite(days) || days < 0) return 0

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
