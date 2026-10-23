/**
 * 账号密码登录（免鉴权路径：中间件对 /api/admin/login 放行）。
 *
 * 与「管理员密钥」登录并存：密钥是超级入口（break-glass），账号是给具体的人
 * 分配降权角色的日常入口。成功后签发会话令牌（库存 sha256，7 天过期），
 * 前端把它放同一个 adminToken cookie —— 服务端按令牌形态自动识别身份。
 */
import { authenticate, createSession } from '../../utils/admin-accounts'
import { resolveAdminToken, safeEqual } from '../../utils/admin-token'
import { recordAdminOperation } from '../../utils/store'
import { fail } from '../../utils/http-error'

const LOGIN_AUDIT_WINDOW_MS = 10_000
const loginFailSeen = new Map<string, number>()

export default defineEventHandler(async (event) => {
    const body = await readBody(event).catch(() => ({}))
    const username = String(body?.username ?? '').trim()
    const password = String(body?.password ?? '')

    const ip = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()
        || event.node.req.socket?.remoteAddress || ''

    // 管理员密钥同样走这个入口：用户名留空（或 admin / master）时，密码按管理密钥校验。
    // 这样登录页只有一个表单 —— 日常账号与 break-glass 密钥都填在「用户名 + 密码」里。
    const isMasterAttempt = username === '' || /^(admin|master)$/i.test(username)
    if (isMasterAttempt && password) {
        const master = resolveAdminToken()
        if (safeEqual(password, master)) {
            return {
                code: 0,
                data: { token: password, expiresAt: null, username: null, role: 'admin', kind: 'master' }
            }
        }
    }

    const auth = authenticate(username, password)
    if (!auth) {
        // 失败也留痕（限流），但绝不能把「账号存在与否」泄露出去 —— 文案统一
        const now = Date.now()
        const key = `${ip}|login`
        const last = loginFailSeen.get(key)
        if (last === undefined || now - last >= LOGIN_AUDIT_WINDOW_MS) {
            loginFailSeen.set(key, now)
            recordAdminOperation({
                method: 'POST',
                path: '/api/admin/login',
                action: '账号登录失败',
                ok: false,
                statusCode: 401,
                ip
            })
        }
        throw fail(401, '登录失败：用户名或密码不正确（或账号已停用）')
    }

    const { token, expiresAt } = createSession(auth.userId)

    return {
        code: 0,
        data: {
            token,
            expiresAt,
            username: auth.username,
            role: auth.role
        }
    }
})
