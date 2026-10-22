import { recordAdminOperation } from '../utils/store'
import { resolveTokenRole } from '../utils/admin-token'
import { fail } from '../utils/http-error'

/**
 * 管理端接口认证：/api/admin/* 需携带 Authorization: Bearer <token>。
 * token 首次启动时自动生成并写入 data/admin-token（运维从该文件读取）。
 * 可用环境变量 NUXT_ADMIN_TOKEN 覆盖（CI/容器部署场景）。
 * 终端上报接口 /api/terminal/* 不在此保护范围（终端无凭据源，保持协议兼容）。
 *
 * 令牌解析与比对见 utils/admin-token.ts：关机/重启接口的「二次验证」复用同一套规则，
 * 避免两处各读一份导致「登录能过、二次验证过不了」。
 */

export default defineEventHandler((event) => {
    if (!event.path.startsWith('/api/admin/')) return

    const header = getHeader(event, 'authorization') ?? ''
    const provided = header.startsWith('Bearer ') ? header.slice('Bearer '.length).trim() : ''
    const role = provided ? resolveTokenRole(provided) : null

    if (!role) {
        // 审计：鉴权失败是安全相关事件，必须留痕（本中间件运行在 admin-oplog 之前，那里捕获不到抛错请求）
        // 但**必须限流**：否则攻击者可用错误令牌洪水把审计表灌爆（同 IP+路径每 10 秒只记 1 条）
        try {
            const forwarded = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()
            const ip = forwarded || event.node.req.socket?.remoteAddress || ''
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

        // 用 fail() 而不是手写 createError：errText 按「body.message → body.data.message」取文案，
        // 只给 statusMessage 会让登录页显示英文「Unauthorized」而不是这里的中文提示
        throw fail(401, '未授权：请先登录（管理令牌无效或缺失）')
    }

    // 只读令牌：能看不能写。写操作在此拦截（而不是进到各接口），
    // 保证「操作日志里的写操作必然出自管理员」这一审计不变量。
    if (role === 'readonly' && WRITE_METHODS.has(String(event.method ?? '').toUpperCase())) {
        try {
            const forwarded = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()
            const ip = forwarded || event.node.req.socket?.remoteAddress || ''
            if (shouldRecordAuthFailure(ip, event.path + '|readonly-write')) {
                recordAdminOperation({
                    method: String(event.method ?? '').toUpperCase(),
                    path: event.path,
                    action: '只读令牌尝试写操作（已拒绝）',
                    ok: false,
                    statusCode: 403,
                    ip
                })
            }
        } catch { /* 审计失败不影响拦截结果 */ }

        throw fail(403, '只读令牌不允许写操作：下发 / 发布 / 删除 / 清理等需要管理员令牌')
    }
})

/** 只读令牌禁止的写方法（GET/HEAD 放行） */
const WRITE_METHODS = new Set(['POST', 'PUT', 'PATCH', 'DELETE'])

/** 401 审计限流：同一「IP+路径」在窗口内只登记一次，防止错误令牌洪水把审计表灌爆 */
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
