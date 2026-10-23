/**
 * 身份解析：把 Bearer 令牌解析成统一的身份（角色 + 操作者）。
 *
 * 三种身份来源（按优先级）：
 *   1. master   —— 管理员密钥（data/admin-token）：超级入口，永不失效（break-glass）
 *   2. session  —— 账号登录会话（POST /api/admin/login 签发，7 天过期，库存 sha256）
 *   3. readonly-token —— 只读令牌文件（向后兼容，等价 readonly 角色）
 *
 * 调用方只认 AdminIdentity，不关心令牌来自哪种介质。
 */
import { resolveAdminToken, resolveReadonlyToken, safeEqual } from './admin-token'
import { resolveSession } from './admin-accounts'

export interface AdminIdentity {
    kind: 'master' | 'session' | 'readonly-token'
    role: string
    /** 审计归因用：master-key / 账号用户名 / readonly-token */
    actor: string
    username: string | null
}

export function resolveIdentity(provided: string): AdminIdentity | null {
    if (!provided) return null
    if (safeEqual(provided, resolveAdminToken())) {
        return { kind: 'master', role: 'admin', actor: 'master-key', username: null }
    }
    const sess = resolveSession(provided)
    if (sess) {
        return { kind: 'session', role: sess.role, actor: sess.username, username: sess.username }
    }
    const readonlyToken = resolveReadonlyToken()
    if (readonlyToken && safeEqual(provided, readonlyToken)) {
        return { kind: 'readonly-token', role: 'readonly', actor: 'readonly-token', username: null }
    }
    return null
}

/** 中间件把身份挂到 event.context 上，oplog / 业务代码从这里取操作者 */
export function identityOf(event: any): AdminIdentity | null {
    return (event?.context as any)?.__adminIdentity ?? null
}
