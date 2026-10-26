/**
 * 角色存储（admin_roles，迁移 v9）。
 *
 * 角色分两类：
 *   - 内置：admin / editor / readonly，由 ensureBuiltinRoles() 在启动时补齐；
 *     **管理员锁定**（locked=1）——权限恒等于 PERMISSIONS 全部、不可改、不可删；
 *     运维 / 只读可改权限，但不可删除。
 *   - 自定义：可新建、改名称与权限、删除；**仍有账号使用时禁止删除**。
 *
 * 权限点本身仍定义在 roles.ts（随代码演进）；这里只存角色到权限点的勾选结果。
 */
import crypto from 'node:crypto'
import { db } from './store-db'
import { PERMISSIONS, BUILTIN_ROLE_KEYS, BUILTIN_ROLES, LOCKED_ROLE } from './roles'

export interface RoleView {
    key: string
    label: string
    permissions: string[]
    builtin: boolean
    locked: boolean
    accountCount: number
    updatedAt: string
}

interface RoleRow {
    role_key: string
    label: string
    permissions: string
    builtin: number
    locked: number
    created_at: string
    updated_at: string
}

function parsePermissions(raw: string): string[] {
    try {
        const list = JSON.parse(raw)
        // 代码里删掉的权限点（历史残留）读时过滤掉，避免矩阵里出现不存在的 key
        if (Array.isArray(list)) return list.map(String).filter(p => p in PERMISSIONS)
    } catch { /* 坏 JSON 按空权限处理，角色仍可登录但无写权限 */ }
    return []
}

/** 校验并规范化权限清单：拒绝拼错的权限点；所有角色固定带 view（查看类接口不校验权限点） */
export function normalizePermissions(input: unknown): string[] {
    const requested = Array.isArray(input) ? input.map(v => String(v)) : []
    const unknown = requested.filter(p => !(p in PERMISSIONS))
    if (unknown.length > 0) throw new Error(`未定义的权限点：${unknown.join('、')}`)
    const picked = new Set(requested)
    picked.add('view')
    return Object.keys(PERMISSIONS).filter(p => picked.has(p))
}

function accountCounts(): Map<string, number> {
    const rows = db.prepare('SELECT role, COUNT(*) AS c FROM admin_users GROUP BY role').all() as any[]
    return new Map(rows.map(r => [String(r.role), Number(r.c ?? 0)]))
}

function accountCountOf(roleKey: string): number {
    return Number(db.prepare('SELECT COUNT(*) AS c FROM admin_users WHERE role = ?').get(roleKey)?.c ?? 0)
}

function toView(row: RoleRow, counts: Map<string, number>): RoleView {
    const locked = Number(row.locked) === 1
    return {
        key: row.role_key,
        label: row.label,
        // 管理员权限不取库里的值：恒为全部权限点 —— 这是「默认管理员权限不可删除」的硬约束
        permissions: locked ? Object.keys(PERMISSIONS) : parsePermissions(row.permissions),
        builtin: Number(row.builtin) === 1,
        locked,
        accountCount: counts.get(row.role_key) ?? 0,
        updatedAt: row.updated_at
    }
}

function mustGetRow(key: string): RoleRow {
    const row = db.prepare('SELECT * FROM admin_roles WHERE role_key = ?').get(String(key ?? '')) as any
    if (!row) throw new Error(`角色不存在：${key}`)
    return row as RoleRow
}

export function listRoles(): RoleView[] {
    const counts = accountCounts()
    const rows = db.prepare('SELECT * FROM admin_roles ORDER BY builtin DESC, created_at, role_key').all() as any[]
    return rows.map(r => toView(r as RoleRow, counts))
}

export function getRole(key: string): RoleView | null {
    const row = db.prepare('SELECT * FROM admin_roles WHERE role_key = ?').get(String(key ?? '')) as any
    return row ? toView(row as RoleRow, accountCounts()) : null
}

export function roleExists(key: string): boolean {
    return !!db.prepare('SELECT 1 AS ok FROM admin_roles WHERE role_key = ?').get(String(key ?? ''))
}

export function roleLabel(key: string): string {
    const row = db.prepare('SELECT label FROM admin_roles WHERE role_key = ?').get(String(key ?? '')) as any
    return row?.label ? String(row.label) : String(key ?? '')
}

export function rolePermissions(key: string): string[] {
    if (String(key) === LOCKED_ROLE) return Object.keys(PERMISSIONS)
    const row = db.prepare('SELECT permissions, locked FROM admin_roles WHERE role_key = ?').get(String(key ?? '')) as any
    if (!row) return []
    if (Number(row.locked) === 1) return Object.keys(PERMISSIONS)
    return parsePermissions(row.permissions)
}

export function roleHasPermission(key: string, perm: string): boolean {
    if (String(key) === LOCKED_ROLE) return true
    return rolePermissions(key).includes(perm)
}

/** 账号页的角色下拉 / 权限矩阵目录：key → { label, permissions, builtin, locked } */
export function roleCatalog(): Record<string, { label: string; permissions: string[]; builtin: boolean; locked: boolean }> {
    const out: Record<string, { label: string; permissions: string[]; builtin: boolean; locked: boolean }> = {}
    for (const r of listRoles()) {
        out[r.key] = { label: r.label, permissions: r.permissions, builtin: r.builtin, locked: r.locked }
    }
    return out
}

/** 建号 / 改角色时校验角色确实存在（自定义角色删除有占用保护，不会留下孤儿引用） */
export function assertAssignableRole(key: string) {
    if (!roleExists(key)) throw new Error(`未知角色：${key}`)
}

function assertLabel(input: unknown, exceptKey = ''): string {
    const label = String(input ?? '').trim()
    if (!label) throw new Error('角色名称不能为空')
    if (label.length > 24) throw new Error('角色名称最多 24 个字符')
    const dup = db.prepare('SELECT role_key FROM admin_roles WHERE label = ? AND role_key <> ?').get(label, exceptKey) as any
    if (dup) throw new Error(`角色名称已存在：${label}`)
    return label
}

export function createRole(labelInput: unknown, permissionsInput: unknown): RoleView {
    const label = assertLabel(labelInput)
    const permissions = normalizePermissions(permissionsInput)
    let key = ''
    do {
        key = `custom_${crypto.randomBytes(4).toString('hex')}`
    } while (roleExists(key))
    const now = new Date().toISOString()
    db.prepare(
        `INSERT INTO admin_roles (role_key, label, permissions, builtin, locked, created_at, updated_at)
         VALUES (?, ?, ?, 0, 0, ?, ?)`
    ).run(key, label, JSON.stringify(permissions), now, now)
    return getRole(key)!
}

export function updateRole(key: string, patch: { label?: unknown; permissions?: unknown }): RoleView {
    const row = mustGetRow(key)
    if (Number(row.locked) === 1) throw new Error('管理员角色已锁定：权限恒为全部，不可修改')

    let label = row.label
    if (patch.label !== undefined) {
        if (Number(row.builtin) === 1) throw new Error('内置角色名称不可修改')
        const next = assertLabel(patch.label, row.role_key)
        if (next !== row.label) label = next
    }

    const permissions = patch.permissions === undefined
        ? parsePermissions(row.permissions)
        : normalizePermissions(patch.permissions)

    db.prepare('UPDATE admin_roles SET label = ?, permissions = ?, updated_at = ? WHERE role_key = ?')
        .run(label, JSON.stringify(permissions), new Date().toISOString(), row.role_key)
    return getRole(row.role_key)!
}

export function deleteRole(key: string) {
    const row = mustGetRow(key)
    if (Number(row.locked) === 1) throw new Error('管理员角色已锁定，不可删除')
    if (Number(row.builtin) === 1) throw new Error('内置角色不可删除（可以修改其权限）')
    const used = accountCountOf(row.role_key)
    if (used > 0) throw new Error(`还有 ${used} 个账号在使用该角色，请先把这些账号改成其他角色`)
    db.prepare('DELETE FROM admin_roles WHERE role_key = ?').run(row.role_key)
}

/**
 * 启动时补齐内置角色（幂等）：
 *   - 缺失就按 roles.ts 的默认权限种入；
 *   - 已存在则强制 builtin=1、管理员 locked=1，并把名称恢复为代码中的名称；
 *   - **不覆盖**运维 / 只读已编辑过的权限。
 */
function ensureBuiltinRoles() {
    const now = new Date().toISOString()
    for (const key of BUILTIN_ROLE_KEYS) {
        const preset = BUILTIN_ROLES[key]
        const exists = db.prepare('SELECT 1 AS ok FROM admin_roles WHERE role_key = ?').get(key)
        if (!exists) {
            db.prepare(
                `INSERT INTO admin_roles (role_key, label, permissions, builtin, locked, created_at, updated_at)
                 VALUES (?, ?, ?, 1, ?, ?, ?)`
            ).run(key, preset.label, JSON.stringify(preset.permissions), key === LOCKED_ROLE ? 1 : 0, now, now)
            continue
        }
        db.prepare('UPDATE admin_roles SET builtin = 1, locked = ?, label = ? WHERE role_key = ?')
            .run(key === LOCKED_ROLE ? 1 : 0, preset.label, key)
    }
}

ensureBuiltinRoles()
