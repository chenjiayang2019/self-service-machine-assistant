/**
 * 初始化动作 · 终端密钥模式：
 *   POST { mode: 'hard' } → 创建 data/terminal-key-required：/api/terminal/* 未带密钥一律 401
 *   POST { mode: 'soft' } → 删除该文件：缺密钥放行但记审计（灰度默认）
 *
 * 需要 accounts.manage（管理员）。切硬模式前应确认「终端密钥缺失」审计已归零（页面会显示近 7 天计数）。
 */
import fs from 'node:fs'
import path from 'node:path'
import { recordAdminOperation } from '../../../utils/store'
import { identityOf } from '../../../utils/admin-identity'
import { DATA_DIR } from '../../../utils/store-db'
import { fail } from '../../../utils/http-error'

const FLAG = path.join(DATA_DIR, 'terminal-key-required')

export default defineEventHandler(async (event) => {
    const body = await readBody(event).catch(() => ({}))
    const mode = String(body?.mode ?? '')
    const identity = identityOf(event)
    const actor = identity?.actor ?? ''
    const ip = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()

    if (mode !== 'hard' && mode !== 'soft') {
        return fail(400, `未知模式：${mode}（可选 hard / soft）`)
    }

    try {
        if (mode === 'hard') {
            fs.mkdirSync(DATA_DIR, { recursive: true })
            fs.writeFileSync(FLAG, '')
        } else {
            fs.rmSync(FLAG, { force: true })
        }
        recordAdminOperation({
            method: 'POST',
            path: event.path,
            action: mode === 'hard' ? '初始化·终端密钥切硬模式（未带密钥 401）' : '初始化·终端密钥切回软模式（缺密钥放行+审计）',
            actor, ok: true, statusCode: 200, ip
        })
        return { code: 0, data: { mode } }
    } catch (err: any) {
        return fail(500, err?.message || '切换失败')
    }
})
