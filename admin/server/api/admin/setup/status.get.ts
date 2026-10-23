/**
 * 初始化状态聚合：给「初始化指引」页提供每一步的真实状态（不是静态文案）。
 *
 * 全部是只读探测，单次几十毫秒：账号数、库驱动与 schema 版本、只读令牌、终端密钥模式、
 * 近 7 天「终端密钥缺失」审计数、最近备份、设备接入数。
 */
import fs from 'node:fs'
import path from 'node:path'
import { db, DB_DRIVER, DB_FILE, DATA_DIR } from '../../../utils/store-db'
import { SCHEMA_VERSION } from '../../../utils/migrations'
import { countAccounts } from '../../../utils/admin-accounts'
import { resolveReadonlyToken } from '../../../utils/admin-token'
import { identityOf } from '../../../utils/admin-identity'

const TERMINAL_KEY_FLAG = path.join(DATA_DIR, 'terminal-key-required')
const BACKUP_DIR = path.join(DATA_DIR, 'backups')

function userVersion(): number {
    try {
        const row = db.prepare('PRAGMA user_version').get() as any
        return Number(row?.user_version ?? 0)
    } catch {
        return 0
    }
}

function countAdmins(): number {
    try {
        return Number(db.prepare("SELECT COUNT(*) AS c FROM admin_users WHERE role = 'admin' AND enabled = 1").get()?.c ?? 0)
    } catch {
        return 0
    }
}

function countDevices(): { total: number, online: number } {
    try {
        const total = Number(db.prepare('SELECT COUNT(*) AS c FROM devices WHERE deleted_at IS NULL').get()?.c ?? 0)
        const since = new Date(Date.now() - 5 * 60_000).toISOString()
        const online = Number(db.prepare('SELECT COUNT(*) AS c FROM devices WHERE deleted_at IS NULL AND last_seen >= ?').get(since)?.c ?? 0)
        return { total, online }
    } catch {
        return { total: 0, online: 0 }
    }
}

function missingTerminalKeyAudits(): number {
    try {
        const since = new Date(Date.now() - 7 * 86400_000).toISOString()
        return Number(db.prepare(
            "SELECT COUNT(*) AS c FROM admin_op_logs WHERE action LIKE '%终端密钥缺失%' AND ts >= ?"
        ).get(since)?.c ?? 0)
    } catch {
        return 0
    }
}

function backupInfo(): { lastAt: string | null, count: number } {
    try {
        const files = fs.readdirSync(BACKUP_DIR)
            .filter(f => /^admin-db-.*\.db$/.test(f))
            .map(f => ({ f, mtime: fs.statSync(path.join(BACKUP_DIR, f)).mtimeMs }))
            .sort((a, b) => b.mtime - a.mtime)
        return {
            lastAt: files.length ? new Date(files[0].mtime).toISOString() : null,
            count: files.length
        }
    } catch {
        return { lastAt: null, count: 0 }
    }
}

export default defineEventHandler((event) => {
    const identity = identityOf(event)
    const version = userVersion()

    return {
        code: 0,
        data: {
            identity: {
                kind: identity?.kind ?? '',
                role: identity?.role ?? '',
                actor: identity?.actor ?? '',
                username: identity?.username ?? null
            },
            server: {
                dbDriver: DB_DRIVER,
                dbFile: DB_DRIVER === 'sqlite' ? DB_FILE : '',
                schemaVersion: version,
                latestSchema: SCHEMA_VERSION,
                schemaReady: version >= SCHEMA_VERSION,
                uptimeSec: Math.round(process.uptime())
            },
            accounts: { total: countAccounts(), admins: countAdmins() },
            readonlyToken: { configured: !!resolveReadonlyToken() },
            terminalKey: {
                mode: fs.existsSync(TERMINAL_KEY_FLAG) ? 'hard' : 'soft',
                missingAudits7d: missingTerminalKeyAudits()
            },
            backup: backupInfo(),
            devices: countDevices(),
            verifyHint: 'scripts/verify.sh（全量 7 关：审计 / 构建 / 测试 / 契约 / UI 冒烟）'
        }
    }
})
