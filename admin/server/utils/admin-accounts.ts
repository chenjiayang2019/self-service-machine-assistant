/**
 * 账号与会话存储（admin_users / admin_sessions，迁移 v7）。
 *
 * 身份模型：管理员密钥（data/admin-token）是**超级入口**（break-glass，永不失效）；
 * 账号是它的「分身」——用于给具体的人分配降权角色、让操作日志能归因到人。
 * 会话令牌只存 sha256（库泄露也拿不到可用令牌），口令用 scrypt 加随机盐。
 */
import crypto from 'node:crypto'
import { db } from './store-db'
import { isKnownRole } from './roles'

const SESSION_TTL_MS = 7 * 24 * 3600 * 1000

export function hashPassword(password: string): string {
    const salt = crypto.randomBytes(16).toString('hex')
    const hash = crypto.scryptSync(password, salt, 64).toString('hex')
    return `${salt}:${hash}`
}

export function verifyPassword(password: string, stored: string): boolean {
    const [salt, hash] = String(stored ?? '').split(':')
    if (!salt || !hash) return false
    const candidate = crypto.scryptSync(password, salt, 64)
    const expected = Buffer.from(hash, 'hex')
    if (candidate.length !== expected.length) return false
    return crypto.timingSafeEqual(candidate, expected)
}

const USERNAME_RE = /^[A-Za-z0-9_.-]{2,32}$/

function assertPassword(pw: string) {
    if (typeof pw !== 'string' || pw.length < 8) throw new Error('密码至少 8 位')
    if (pw.length > 128) throw new Error('密码过长')
}

function assertRole(role: string) {
    if (!isKnownRole(role)) throw new Error(`未知角色：${role}（可选 admin / editor / readonly）`)
}

export interface AccountRow {
    id: number
    username: string
    role: string
    enabled: number
    note: string
    created_at: string
    last_login_at: string | null
}

export function listAccounts(): AccountRow[] {
    return db.prepare(
        `SELECT id, username, role, enabled, note, created_at, last_login_at
         FROM admin_users ORDER BY id`
    ).all() as unknown as AccountRow[]
}

export function countAccounts(): number {
    return Number(db.prepare('SELECT COUNT(*) AS c FROM admin_users').get()?.c ?? 0)
}

export function createAccount(username: string, password: string, role: string, note = ''): AccountRow {
    const name = String(username ?? '').trim()
    if (!USERNAME_RE.test(name)) throw new Error('用户名限 2~32 位字母/数字/._-')
    assertPassword(password)
    assertRole(role)
    try {
        db.prepare(
            `INSERT INTO admin_users (username, password_hash, role, enabled, note, created_at)
             VALUES (?, ?, ?, 1, ?, ?)`
        ).run(name, hashPassword(password), role, String(note ?? ''), new Date().toISOString())
    } catch (err: any) {
        if (/UNIQUE/.test(String(err?.message))) throw new Error(`用户名已存在：${name}`)
        throw err
    }
    // 只返回对外字段：**password_hash 绝不能出服务端**（曾经 SELECT * 直接回给前端）
    return db.prepare(
        `SELECT id, username, role, enabled, note, created_at, last_login_at
         FROM admin_users WHERE username = ?`
    ).get(name) as unknown as AccountRow
}

function mustGet(id: number): AccountRow {
    const row = db.prepare('SELECT * FROM admin_users WHERE id = ?').get(id) as any
    if (!row) throw new Error(`账号不存在：#${id}`)
    return row as AccountRow
}

export function resetPassword(id: number, password: string) {
    assertPassword(password)
    mustGet(id)
    db.prepare('UPDATE admin_users SET password_hash = ? WHERE id = ?').run(hashPassword(password), id)
}

export function setAccountEnabled(id: number, enabled: boolean) {
    mustGet(id)
    db.prepare('UPDATE admin_users SET enabled = ? WHERE id = ?').run(enabled ? 1 : 0, id)
    // 停用即踢下线：该账号的全部会话立即作废
    if (!enabled) db.prepare('DELETE FROM admin_sessions WHERE user_id = ?').run(id)
}

export function setAccountRole(id: number, role: string) {
    assertRole(role)
    mustGet(id)
    db.prepare('UPDATE admin_users SET role = ? WHERE id = ?').run(role, id)
}

export function deleteAccount(id: number) {
    mustGet(id)
    db.prepare('DELETE FROM admin_sessions WHERE user_id = ?').run(id)
    db.prepare('DELETE FROM admin_users WHERE id = ?').run(id)
}

/** 口令校验 + 登录（停用的账号拒绝）；成功后记 last_login_at */
export function authenticate(username: string, password: string): { userId: number; username: string; role: string } | null {
    const row = db.prepare('SELECT * FROM admin_users WHERE username = ?').get(String(username ?? '').trim()) as any
    if (!row) return null
    if (!row.enabled) return null
    if (!verifyPassword(password, row.password_hash)) return null
    db.prepare('UPDATE admin_users SET last_login_at = ? WHERE id = ?').run(new Date().toISOString(), row.id)
    return { userId: row.id, username: row.username, role: row.role }
}

const sha256 = (v: string) => crypto.createHash('sha256').update(v).digest('hex')

/** 创建会话：令牌只下发一次，库里存 sha256；顺手清理过期会话 */
export function createSession(userId: number): { token: string; expiresAt: string } {
    const token = crypto.randomBytes(32).toString('hex')
    const expiresAt = new Date(Date.now() + SESSION_TTL_MS).toISOString()
    try {
        db.prepare('DELETE FROM admin_sessions WHERE expires_at < ?').run(new Date().toISOString())
    } catch { /* 清理失败不影响登录 */ }
    db.prepare('INSERT INTO admin_sessions (token_hash, user_id, created_at, expires_at) VALUES (?, ?, ?, ?)')
        .run(sha256(token), userId, new Date().toISOString(), expiresAt)
    return { token, expiresAt }
}

export function resolveSession(token: string): { username: string; role: string } | null {
    const row = db.prepare(
        `SELECT u.username, u.role, u.enabled, s.expires_at
         FROM admin_sessions s JOIN admin_users u ON u.id = s.user_id
         WHERE s.token_hash = ?`
    ).get(sha256(token)) as any
    if (!row) return null
    if (!row.enabled) return null
    if (new Date(row.expires_at).getTime() < Date.now()) return null
    return { username: row.username, role: row.role }
}

export function destroySession(token: string) {
    db.prepare('DELETE FROM admin_sessions WHERE token_hash = ?').run(sha256(token))
}
