/**
 * 初始化自检的历史（迁移 v8 的 self_checks 表）。
 *
 * 只留最近 KEEP 条：自检是高频动作（每次点一下一行），历史只需要「最近是否稳定通过」，
 * 不需要当审计用——审计仍在 admin_op_logs（自检会写一条 action='初始化·自检'）。
 */
import { db } from './store-db'

const KEEP = 50

export interface SelfCheckRecord {
    id: number
    ts: string
    ok: boolean
    actor: string
    failed: string[]
}

/** 写入一次自检结果（内部按 KEEP 滚动清理） */
export function recordSelfCheck(input: {
    ok: boolean
    actor: string
    items: Array<{ key: string, ok: boolean }>
}): void {
    const failed = input.items.filter(i => !i.ok).map(i => i.key).join(',')
    db.prepare(
        'INSERT INTO self_checks (ts, ok, actor, failed, items) VALUES (?, ?, ?, ?, ?)'
    ).run(
        new Date().toISOString(),
        input.ok ? 1 : 0,
        String(input.actor ?? ''),
        failed,
        JSON.stringify(input.items)
    )
    try {
        db.prepare(`DELETE FROM self_checks WHERE id NOT IN (SELECT id FROM self_checks ORDER BY id DESC LIMIT ${KEEP})`).run()
    } catch { /* 清理失败不影响结果 */ }
}

/** 最近 N 次自检（时间倒序） */
export function listSelfChecks(limit = 10): SelfCheckRecord[] {
    const n = Math.min(50, Math.max(1, Number(limit) || 10))
    const rows = db.prepare(
        'SELECT id, ts, ok, actor, failed FROM self_checks ORDER BY id DESC LIMIT ?'
    ).all(n) as any[]
    return rows.map(r => ({
        id: Number(r.id),
        ts: String(r.ts),
        ok: !!r.ok,
        actor: String(r.actor ?? ''),
        failed: String(r.failed ?? '').split(',').filter(Boolean)
    }))
}
