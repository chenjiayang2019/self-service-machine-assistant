/**
 * 角色与权限目录（**固定三角色**，权限点在代码里定义）。
 *
 * 为什么不做自定义角色：内网运维台的使用者是个位数，三档足够；
 * 权限点收在代码里，「谁能干什么」翻这个文件即可，不依赖数据库里的配置被改坏。
 *
 * 权限点语义：
 *   - 不带权限点 = 只需要登录（GET/HEAD 查看类）；
 *   - 带权限点   = 写操作，中间件按「路径前缀 → 权限点」映射后校验角色。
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

export type AdminRole = 'admin' | 'editor' | 'readonly'

export const ROLE_PRESETS: Record<AdminRole, { label: string; permissions: string[] }> = {
    // 管理员：全部权限（管理员密钥同权）
    admin: { label: '管理员', permissions: Object.keys(PERMISSIONS) },
    // 运维：日常发布与设备管理；不含系统命令（重启/关机）、审计清理、账号管理
    editor: {
        label: '运维',
        permissions: ['view', 'publish.upgrade', 'publish.nginx', 'devices.write', 'config.write', 'logs.manage']
    },
    // 只读：仅查看
    readonly: { label: '只读', permissions: ['view'] }
}

export function isKnownRole(role: string): role is AdminRole {
    return role === 'admin' || role === 'editor' || role === 'readonly'
}

export function roleLabel(role: string): string {
    return isKnownRole(role) ? ROLE_PRESETS[role].label : role
}

export function roleHasPermission(role: string, perm: string): boolean {
    return isKnownRole(role) && ROLE_PRESETS[role].permissions.includes(perm)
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
