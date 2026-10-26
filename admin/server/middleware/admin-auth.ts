import { recordAdminOperation } from '../utils/store'
import { resolveIdentity } from '../utils/admin-identity'
import { permissionForRequest, PERMISSIONS } from '../utils/roles'
import { roleHasPermission, roleLabel } from '../utils/admin-roles'
import { fail } from '../utils/http-error'

/**
 * 管理端接口认证 + 写权限校验：/api/admin/* 需携带 Authorization: Bearer <token>。
 *
 * 身份三来源（utils/admin-identity.ts 的 resolveIdentity）：
 *   - master：管理员密钥（data/admin-token）——超级入口，全权（break-glass，永不失效）；
 *   - session：账号登录会话（POST /api/admin/login 签发）——固定三角色 admin/editor/readonly；
 *   - readonly-token：只读令牌文件——向后兼容，等价 readonly 角色。
 *
 * 写操作按「路径前缀 → 权限点」校验（utils/roles.ts）：**fail-closed**——未登记前缀的
 * 写请求只有管理员能过，防止以后新增接口忘了映射被运维/只读越权。
 *
 * 免鉴权路径：/api/admin/login（账号密码登录本身不能要求已登录）。
 *
 * 审计：
 *   - 401/403 在本中间件记（admin-oplog 捕获不到抛错请求），同 IP+路径 10 秒限流防洪水；
 *   - 身份挂在 event.context.__adminIdentity，admin-oplog 从中取操作者（actor）落库。
 */

const PUBLIC_PATHS = new Set(['/api/admin/login'])

export default defineEventHandler((event) => {
    if (!event.path.startsWith('/api/admin/')) return
    if (PUBLIC_PATHS.has(event.path)) return

    const header = getHeader(event, 'authorization') ?? ''
    const provided = header.startsWith('Bearer ') ? header.slice('Bearer '.length).trim() : ''
    const identity = provided ? resolveIdentity(provided) : null

    if (!identity) {
        try {
            const ip = clientIp(event)
            if (shouldRecordAuthFailure(ip, event.path)) {
                recordAdminOperation({
                    method: String(event.method ?? '').toUpperCase(),
                    path: event.path,
                    action: '鉴权失败（管理令牌无效或缺失）',
                    ok: false,
                    statusCode: 401,
                    ip
                })
            }
        } catch { /* 审计失败不影响鉴权结果 */ }

        throw fail(401, '未授权：请先登录（管理令牌无效或缺失）')
    }

    // 身份挂到 context：admin-oplog 取 actor、业务接口取 username/role 都从这里走
    ;(event.context as any).__adminIdentity = identity

    const perm = permissionForRequest(String(event.method ?? ''), event.path)
    if (perm && !(identity.role === 'admin' || roleHasPermission(identity.role, perm))) {
        const needText = perm === 'UNMAPPED'
            ? '管理员权限（该写接口未登记权限点，fail-closed）'
            : `「${PERMISSIONS[perm] ?? perm}」`
        try {
            const ip = clientIp(event)
            if (shouldRecordAuthFailure(ip, event.path + '|perm')) {
                recordAdminOperation({
                    method: String(event.method ?? '').toUpperCase(),
                    path: event.path,
                    action: `权限不足（角色 ${roleLabel(identity.role)} 缺 ${perm}）`,
                    actor: identity.actor,
                    ok: false,
                    statusCode: 403,
                    ip
                })
            }
        } catch { /* 审计失败不影响拦截结果 */ }

        throw fail(403, `权限不足：该操作需要${needText}（当前角色：${roleLabel(identity.role)}）`)
    }
})

function clientIp(event: any): string {
    const forwarded = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()
    return forwarded || event.node.req.socket?.remoteAddress || ''
}

/** 401/403 审计限流：同一「IP+路径」在窗口内只登记一次，防止洪水把审计表灌爆 */
const AUTH_FAIL_WINDOW_MS = 10_000
const authFailSeen = new Map<string, number>()

function shouldRecordAuthFailure(ip: string, path: string): boolean {
    const now = Date.now()
    // 顺带清理过期键，避免 Map 无界增长（最多 10 分钟前的记录）
    if (authFailSeen.size > 5000) {
        for (const [k, ts] of authFailSeen) {
            if (now - ts > 600_000) authFailSeen.delete(k)
        }
    }
    const key = `${ip}|${path}`
    const last = authFailSeen.get(key)
    if (last !== undefined && now - last < AUTH_FAIL_WINDOW_MS) return false
    authFailSeen.set(key, now)
    return true
}

