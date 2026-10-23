/**
 * 单账号操作（需要 accounts.manage 权限）：
 * PATCH  /api/admin/accounts/:id   { action: 'reset-password' | 'enable' | 'disable' | 'set-role', password?, role? }
 * DELETE /api/admin/accounts/:id   删除账号（连带其全部会话）
 */
import {
    resetPassword,
    setAccountEnabled,
    setAccountRole,
    deleteAccount,
    listAccounts
} from '../../../utils/admin-accounts'
import { identityOf } from '../../../utils/admin-identity'
import { fail } from '../../../utils/http-error'

export default defineEventHandler(async (event) => {
    const method = String(event.method ?? '').toUpperCase()
    const id = Number(getRouterParam(event, 'id'))
    const identity = identityOf(event)
    const actor = identity?.actor ?? ''
    const ip = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()

    try {
        if (Number.isInteger(id) && id > 0) {
            const row = listAccounts().find(a => a.id === id)
            const target = row?.username ?? `#${id}`

            if (method === 'PATCH') {
                const body = await readBody(event).catch(() => ({}))
                const action = String(body?.action ?? '')
                if (action === 'reset-password') {
                    resetPassword(id, String(body?.password ?? ''))
                    recordAdminOperation({ method, path: event.path, action: `重置账号 ${target} 的密码`, target, actor, ok: true, statusCode: 200, ip })
                    return { code: 0 }
                }
                if (action === 'enable') {
                    setAccountEnabled(id, true)
                    recordAdminOperation({ method, path: event.path, action: `启用账号 ${target}`, target, actor, ok: true, statusCode: 200, ip })
                    return { code: 0 }
                }
                if (action === 'disable') {
                    setAccountEnabled(id, false)
                    recordAdminOperation({ method, path: event.path, action: `停用账号 ${target}（会话已全部作废）`, target, actor, ok: true, statusCode: 200, ip })
                    return { code: 0 }
                }
                if (action === 'set-role') {
                    setAccountRole(id, String(body?.role ?? ''))
                    recordAdminOperation({ method, path: event.path, action: `账号 ${target} 角色调整为 ${body?.role}`, target, actor, ok: true, statusCode: 200, ip })
                    return { code: 0 }
                }
                throw new Error(`未知操作：${action}`)
            }

            if (method === 'DELETE') {
                deleteAccount(id)
                recordAdminOperation({ method, path: event.path, action: `删除账号 ${target}`, target, actor, ok: true, statusCode: 200, ip })
                return { code: 0 }
            }
        }

        throw new Error(`不支持的方法：${method}`)
    } catch (err: any) {
        return fail(400, err?.message || '账号操作失败')
    }
})
