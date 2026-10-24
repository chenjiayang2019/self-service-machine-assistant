/**
 * 初始化动作 · 立即备份（仅 SQLite）：
 *   POST → VACUUM INTO 生成一致性快照到 data/backups/，滚动保留 14 份，返回文件名与大小。
 *
 * PG / MySQL 请用各自的 pg_dump / mysqldump —— 这里明确 400，避免给出「假备份」。
 * 需要 accounts.manage（管理员）。
 */
import fs from 'node:fs'
import path from 'node:path'
import { db, DB_DRIVER, DATA_DIR } from '../../../utils/store-db'
import { recordAdminOperation } from '../../../utils/store'
import { identityOf } from '../../../utils/admin-identity'
import { fail } from '../../../utils/http-error'

const BACKUP_DIR = path.join(DATA_DIR, 'backups')
const KEEP = 14

export default defineEventHandler((event) => {
    if (DB_DRIVER !== 'sqlite') {
        return fail(400, `当前数据库引擎（${DB_DRIVER}）不支持该备份方式：请用 pg_dump / mysqldump`)
    }

    const identity = identityOf(event)
    const actor = identity?.actor ?? ''
    const ip = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()

    try {
        fs.mkdirSync(BACKUP_DIR, { recursive: true })
        // 文件名用当地时间（与 backup-admin-db.mjs 一致；UTC 会让运维看文件名差 8 小时）
        const d = new Date()
        const pad = (n: number) => String(n).padStart(2, '0')
        const stamp = `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}-${pad(d.getHours())}-${pad(d.getMinutes())}-${pad(d.getSeconds())}`
        const target = path.join(BACKUP_DIR, `admin-db-${stamp}.db`)
        try { fs.rmSync(target, { force: true }) } catch { /* 同名残留 */ }

        // VACUUM INTO 只需源库读锁，控制中心在线时可跑；目标文件路径需转义单引号
        db.exec(`VACUUM INTO '${target.replace(/'/g, "''")}'`)

        const size = fs.statSync(target).size
        if (!size) return fail(500, '备份产物为空')

        // 滚动清理
        const files = fs.readdirSync(BACKUP_DIR)
            .filter(f => /^admin-db-\d{4}-\d{2}-\d{2}-\d{2}-\d{2}-\d{2}\.db$/.test(f))
            .sort()
        while (files.length > KEEP) {
            try { fs.rmSync(path.join(BACKUP_DIR, files.shift() as string), { force: true }) } catch { /* 占用则下次 */ }
        }

        recordAdminOperation({
            method: 'POST', path: event.path,
            action: `初始化·立即备份（${(size / 1024 / 1024).toFixed(2)} MB）`,
            target: path.basename(target), actor, ok: true, statusCode: 200, ip
        })
        return { code: 0, data: { file: path.basename(target), size } }
    } catch (err: any) {
        return fail(500, err?.message || '备份失败')
    }
})
