/**
 * 权限目录与内置角色的**初始定义**。
 *
 * 权限点固定在代码里（新增能力就加一条，见 PERMISSIONS）；角色本身存数据库
 * （admin_roles，迁移 v9），可以在「角色权限」页增删改。
 * 内置三个角色由迁移种入：管理员锁定（权限恒为全部、不可改不可删），
 * 运维 / 只读可改权限但不可删除。
 *
 * 运行时读取角色请用 server/utils/admin-roles.ts（roleLabel / rolePermissions /
 * roleHasPermission），不要在这里做 DB 查询 —— 本文件保持纯常量，供种子与静态校验使用。
 */

export const PERMISSIONS: Record<string, string> = {
    view: '查看全部页面与数据',
    'publish.upgrade': '发布程序升级',
    'publish.nginx': '发布网页包 / 前端配置 / 前端控制命令',
    'publish.system': '下发系统命令（重启 / 关机 / 截屏）',
    'devices.write': '设备分组与台账写操作',
    'config.write': '下发终端配置',
    'logs.manage': '运行日志采集与清理',
    'audit.manage': '清理操作日志（审计）',
    'accounts.manage': '账号与角色管理'
}

export const BUILTIN_ROLE_KEYS = ['admin', 'editor', 'readonly'] as const
export type BuiltinRole = typeof BUILTIN_ROLE_KEYS[number]

export const BUILTIN_ROLES: Record<BuiltinRole, { label: string; permissions: string[] }> = {
    admin: { label: '管理员', permissions: Object.keys(PERMISSIONS) },
    // 运维：日常发布与设备管理；不含系统命令（重启/关机）、审计清理、账号管理
    editor: {
        label: '运维',
        permissions: ['view', 'publish.upgrade', 'publish.nginx', 'devices.write', 'config.write', 'logs.manage']
    },
    readonly: { label: '只读', permissions: ['view'] }
}

/** 管理员角色锁定：权限恒为全部，不可编辑、不可删除 */
export const LOCKED_ROLE = 'admin'

export function isBuiltinRole(key: string): key is BuiltinRole {
    return (BUILTIN_ROLE_KEYS as readonly string[]).includes(key)
}

/**
 * 写方法 → 权限点的路径映射（按前缀匹配，取第一个命中）。
 * 返回 null = 该请求不需要权限点（GET/HEAD，或登录/登出/自身信息）。
 * 返回 'UNMAPPED' = 未登记前缀的写请求 —— **fail-closed**：只有管理员能过，
 * 防止以后新增接口忘了映射被运维/只读越权（会以 403 暴露出来提醒补映射）。
 */
const WRITE_PERM_BY_PREFIX: Array<[string, string]> = [
    ['/api/admin/upgrade', 'publish.upgrade'],
    ['/api/admin/nginx', 'publish.nginx'],
    ['/api/admin/system', 'publish.system'],
    ['/api/admin/config', 'config.write'],
    ['/api/admin/logs', 'logs.manage'],
    ['/api/admin/oplog', 'audit.manage'],
    ['/api/admin/devices', 'devices.write'],
    ['/api/admin/groups', 'devices.write'],
    ['/api/admin/accounts', 'accounts.manage'],
    ['/api/admin/roles', 'accounts.manage'],
    // 初始化参数（只读令牌 / 终端密钥模式 / 立即备份）属于管理员动作
    ['/api/admin/setup', 'accounts.manage']
]

const WRITE_METHODS = new Set(['POST', 'PUT', 'PATCH', 'DELETE'])

export function permissionForRequest(method: string, path: string): string | null {
    if (!WRITE_METHODS.has(String(method ?? '').toUpperCase())) return null
    if (path === '/api/admin/login' || path === '/api/admin/logout') return null
    for (const [prefix, perm] of WRITE_PERM_BY_PREFIX) {
        if (path.startsWith(prefix)) return perm
    }
    return 'UNMAPPED'
}
