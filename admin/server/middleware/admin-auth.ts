import fs from 'node:fs'
import path from 'node:path'
import crypto from 'node:crypto'

/**
 * 管理端接口认证：/api/admin/* 需携带 Authorization: Bearer <token>。
 * token 首次启动时自动生成并写入 data/admin-token（运维从该文件读取）。
 * 可用环境变量 NUXT_ADMIN_TOKEN 覆盖（CI/容器部署场景）。
 * 终端上报接口 /api/terminal/* 不在此保护范围（终端无凭据源，保持协议兼容）。
 */

const TOKEN_FILE = path.join(process.cwd(), 'data', 'admin-token')

let cachedToken: string | null = null

function resolveToken(): string {
    if (cachedToken) return cachedToken

    const fromEnv = process.env.NUXT_ADMIN_TOKEN?.trim()
    if (fromEnv) {
        cachedToken = fromEnv
        return cachedToken
    }

    try {
        if (fs.existsSync(TOKEN_FILE)) {
            const existing = fs.readFileSync(TOKEN_FILE, 'utf8').trim()
            if (existing) {
                cachedToken = existing
                return cachedToken
            }
        }
        // 首次启动：生成随机 token 并落盘
        const generated = crypto.randomBytes(32).toString('hex')
        fs.mkdirSync(path.dirname(TOKEN_FILE), { recursive: true })
        fs.writeFileSync(TOKEN_FILE, generated, { mode: 0o600 })
        console.log(`[admin-auth] 已生成管理令牌并写入 ${TOKEN_FILE}，请在登录页使用该令牌`)
        cachedToken = generated
        return generated
    } catch (err) {
        // 数据目录不可写时退化为进程内随机 token（重启失效，仅保证不裸奔）
        console.error(`[admin-auth] 令牌文件不可用，使用进程内临时令牌：${(err as Error).message}`)
        cachedToken = crypto.randomBytes(32).toString('hex')
        return cachedToken
    }
}

function safeEqual(a: string, b: string): boolean {
    const bufA = Buffer.from(a)
    const bufB = Buffer.from(b)
    if (bufA.length !== bufB.length) return false
    return crypto.timingSafeEqual(bufA, bufB)
}

export default defineEventHandler((event) => {
    if (!event.path.startsWith('/api/admin/')) return

    const expected = resolveToken()
    const header = getHeader(event, 'authorization') ?? ''
    const provided = header.startsWith('Bearer ') ? header.slice('Bearer '.length).trim() : ''

    if (!provided || !safeEqual(provided, expected)) {
        throw createError({
            statusCode: 401,
            statusMessage: 'Unauthorized',
            data: { code: 401, message: '未授权：请先登录（管理令牌无效或缺失）' }
        })
    }
})
