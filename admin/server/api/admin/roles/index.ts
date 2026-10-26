/**
 * 角色管理（需要 accounts.manage 权限；master-key 同权）。
 * GET  /api/admin/roles   角色列表（含账号占用数）+ 权限点目录
 * POST /api/admin/roles   新建自定义角色 { label, permissions: string[] }
 * （单个角色见 [key].ts：PATCH 改名称/权限，DELETE 删除）
 */
import { listRoles, createRole } from '../../../utils/admin-roles'
import { PERMISSIONS } from '../../../utils/roles'
import { identityOf } from '../../../utils/admin-identity'
import { recordAdminOperation } from '../../../utils/store'
import { fail } from '../../../utils/http-error'

export default defineEventHandler(async (event) => {
    const method = String(event.method ?? '').toUpperCase()
    const identity = identityOf(event)
    const actor = identity?.actor ?? ''
    const ip = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()

    try {
        if (method === 'GET') {
            return { code: 0, data: { roles: listRoles(), permissions: PERMISSIONS } }
        }

        if (method === 'POST') {
            const body = await readBody(event).catch(() => ({}))
            const role = createRole(body?.label, body?.permissions)
            recordAdminOperation({
                method, path: event.path,
                action: `创建角色 ${role.label}（${role.permissions.length} 个权限点）`,
                target: role.key, actor, ok: true, statusCode: 200, ip
            })
            return { code: 0, data: { role } }
        }

        throw new Error(`不支持的方法：${method}`)
    } catch (err: any) {
        return fail(400, err?.message || '角色操作失败')
    }
})
