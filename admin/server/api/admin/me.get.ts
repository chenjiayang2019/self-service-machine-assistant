/**
 * 当前令牌的角色查询：登录页用它区分「管理员 / 只读」并驱动顶栏徽标。
 *
 * **角色信息仅用于界面展示**——真正的写权限始终由 admin-auth 中间件在每个请求上强制，
 * 前端拿到什么都绕不过去。
 */
import { resolveTokenRole } from '../../utils/admin-token'
import { fail } from '../../utils/http-error'

export default defineEventHandler((event) => {
    const header = getHeader(event, 'authorization') ?? ''
    const provided = header.startsWith('Bearer ') ? header.slice('Bearer '.length).trim() : ''
    const role = resolveTokenRole(provided)

    if (!role) {
        throw fail(401, '未授权：管理令牌无效或缺失')
    }

    return { code: 0, data: { role } }
})
