/**
 * 账号管理（需要 accounts.manage 权限；master-key 同权）。
 * GET  /api/admin/accounts   列表
 * POST /api/admin/accounts   建号 { username, password, role, note }
 * （单账号操作见 [id].ts；角色/权限目录见 roles.get.ts）
 */
import { listAccounts, createAccount } from '../../../utils/admin-accounts'
import { identityOf } from '../../../utils/admin-identity'
import { fail } from '../../../utils/http-error'

export default defineEventHandler(async (event) => {
    const method = String(event.method ?? '').toUpperCase()
    const identity = identityOf(event)
    const actor = identity?.actor ?? ''
    const ip = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()

    try {
        if (method === 'GET') {
            return { code: 0, data: { accounts: listAccounts() } }
        }

        if (method === 'POST') {
            const body = await readBody(event).catch(() => ({}))
            const row = createAccount(
                String(body?.username ?? ''),
                String(body?.password ?? ''),
                String(body?.role ?? 'editor'),
                String(body?.note ?? '')
            )
            recordAdminOperation({
                method, path: event.path,
                action: `创建账号 ${row.username}（角色 ${row.role}）`,
                target: row.username, actor, ok: true, statusCode: 200, ip
            })
            return { code: 0, data: { account: row } }
        }

        throw new Error(`不支持的方法：${method}`)
    } catch (err: any) {
        // 业务错误（用户名重复 / 密码太短 / 未知角色等）→ 400 + 明确文案
        return fail(400, err?.message || '账号操作失败')
    }
})
