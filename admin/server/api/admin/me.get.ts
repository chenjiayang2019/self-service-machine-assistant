/**
 * 当前身份信息：角色 / 用户名 / 权限点清单 / 是否尚无账号（首次引导用）。
 *
 * 角色与权限仅用于界面展示（菜单显隐、徽标、禁用态）；真正的写权限始终由
 * admin-auth 中间件在每个请求上强制 —— 前端拿到什么都绕不过去。
 */
import { resolveIdentity } from '../../utils/admin-identity'
import { countAccounts } from '../../utils/admin-accounts'
import { ROLE_PRESETS } from '../../utils/roles'
import { fail } from '../../utils/http-error'

export default defineEventHandler((event) => {
    const header = getHeader(event, 'authorization') ?? ''
    const provided = header.startsWith('Bearer ') ? header.slice('Bearer '.length).trim() : ''
    const identity = resolveIdentity(provided)

    if (!identity) {
        throw fail(401, '未授权：管理令牌无效或缺失')
    }

    return {
        code: 0,
        data: {
            role: identity.role,
            username: identity.username,
            actor: identity.actor,
            kind: identity.kind,
            permissions: (ROLE_PRESETS as any)[identity.role]?.permissions
                ?? ROLE_PRESETS.readonly.permissions,
            // 尚无任何账号 = 还在做首次初始化：顶栏提示去创建账号
            hasAccounts: countAccounts() > 0
        }
    }
})
