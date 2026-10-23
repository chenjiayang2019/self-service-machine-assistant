/**
 * 登出：销毁当前会话（master-key / readonly-token 无会话实体，直接返回成功）。
 */
import { destroySession } from '../../utils/admin-accounts'

export default defineEventHandler((event) => {
    const header = getHeader(event, 'authorization') ?? ''
    const provided = header.startsWith('Bearer ') ? header.slice('Bearer '.length).trim() : ''
    if (provided) {
        try { destroySession(provided) } catch { /* 登出失败不影响返回 */ }
    }
    return { code: 0 }
})
