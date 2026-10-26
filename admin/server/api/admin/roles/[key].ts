/**
 * 单个角色（需要 accounts.manage 权限）：
 * PATCH  /api/admin/roles/:key   { label?, permissions?: string[] }
 * DELETE /api/admin/roles/:key   删除角色（管理员锁定；内置角色与仍有账号的角色禁止删除）
 */
import { updateRole, deleteRole } from '../../../utils/admin-roles'
import { identityOf } from '../../../utils/admin-identity'
import { recordAdminOperation } from '../../../utils/store'
import { fail } from '../../../utils/http-error'

export default defineEventHandler(async (event) => {
    const method = String(event.method ?? '').toUpperCase()
    const key = decodeURIComponent(String(getRouterParam(event, 'key') ?? ''))
    const identity = identityOf(event)
    const actor = identity?.actor ?? ''
    const ip = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()

    try {
        if (method === 'PATCH') {
            const body = await readBody(event).catch(() => ({}))
            const role = updateRole(key, { label: body?.label, permissions: body?.permissions })
            recordAdminOperation({
                method, path: event.path,
                action: `修改角色 ${role.label}（${role.permissions.length} 个权限点）`,
                target: role.key, actor, ok: true, statusCode: 200, ip
            })
            return { code: 0, data: { role } }
        }

        if (method === 'DELETE') {
            deleteRole(key)
            recordAdminOperation({
                method, path: event.path,
                action: `删除角色 ${key}`,
                target: key, actor, ok: true, statusCode: 200, ip
            })
            return { code: 0 }
        }

        throw new Error(`不支持的方法：${method}`)
    } catch (err: any) {
        return fail(400, err?.message || '角色操作失败')
    }
})
