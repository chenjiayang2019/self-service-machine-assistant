/**
 * 初始化动作 · 只读令牌（可选）：
 *   POST { action: 'generate' } → 生成随机串写入 data/admin-token-readonly，**明文只返回这一次**
 *   POST { action: 'revoke' }   → 删除文件（立即生效，每请求重读、不走缓存）
 *
 * 需要 accounts.manage（管理员）。操作写审计（admin-oplog 跳过 setup 前缀，避免重复记录）。
 */
import fs from 'node:fs'
import path from 'node:path'
import crypto from 'node:crypto'
import { recordAdminOperation } from '../../../utils/store'
import { identityOf } from '../../../utils/admin-identity'
import { DATA_DIR } from '../../../utils/store-db'
import { fail } from '../../../utils/http-error'

const RO_FILE = path.join(DATA_DIR, 'admin-token-readonly')

export default defineEventHandler(async (event) => {
    const body = await readBody(event).catch(() => ({}))
    const action = String(body?.action ?? '')
    const identity = identityOf(event)
    const actor = identity?.actor ?? ''
    const ip = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()

    try {
        if (action === 'generate') {
            const token = crypto.randomBytes(24).toString('hex')
            fs.mkdirSync(DATA_DIR, { recursive: true })
            fs.writeFileSync(RO_FILE, token, { mode: 0o600 })
            recordAdminOperation({
                method: 'POST', path: event.path, action: '初始化·生成只读令牌',
                actor, ok: true, statusCode: 200, ip
            })
            // 明文只返回这一次：库里/日志里都不落
            return { code: 0, data: { token } }
        }

        if (action === 'revoke') {
            try { fs.rmSync(RO_FILE, { force: true }) } catch { /* 忽略 */ }
            recordAdminOperation({
                method: 'POST', path: event.path, action: '初始化·吊销只读令牌',
                actor, ok: true, statusCode: 200, ip
            })
            return { code: 0 }
        }

        return fail(400, `未知操作：${action}（可选 generate / revoke）`)
    } catch (err: any) {
        return fail(500, err?.message || '只读令牌操作失败')
    }
})
