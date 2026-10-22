import fs from 'node:fs'
import path from 'node:path'
import crypto from 'node:crypto'

/**
 * 管理令牌的解析与比对（中间件与「二次验证」接口共用）。
 *
 * 抽成独立文件的原因：关机/重启这类不可逆操作除了常规 Bearer 鉴权，还要求**再提交一次令牌**，
 * 而令牌来源的解析规则（环境变量优先 → data/admin-token → 首次生成）必须与中间件完全一致，
 * 否则会出现「登录能过、二次验证过不了」或更糟的「两边认的令牌不同」。
 */

const TOKEN_FILE = path.join(process.cwd(), 'data', 'admin-token')

let cachedToken: string | null = null

/** 解析管理令牌：NUXT_ADMIN_TOKEN 优先；否则读 data/admin-token；都没有则生成并落盘 */
export function resolveAdminToken(): string {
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

const READONLY_TOKEN_FILE = path.join(process.cwd(), 'data', 'admin-token-readonly')

/**
 * 只读令牌（**可选**）：创建 data/admin-token-readonly（或设环境变量 NUXT_ADMIN_TOKEN_READONLY）后，
 * 该令牌可登录并查看全部页面，但任何写方法（POST/PUT/PATCH/DELETE）一律 403。
 * 不配置则该角色不存在，鉴权行为与旧版完全一致。
 *
 * 每次请求都重新读文件（不走进程内缓存）：只读令牌是运维手工增删的，删掉必须立即生效。
 */
export function resolveReadonlyToken(): string | null {
    const fromEnv = process.env.NUXT_ADMIN_TOKEN_READONLY?.trim()
    if (fromEnv) return fromEnv
    try {
        if (!fs.existsSync(READONLY_TOKEN_FILE)) return null
        const token = fs.readFileSync(READONLY_TOKEN_FILE, 'utf8').trim()
        return token || null
    } catch {
        return null
    }
}

export type AdminRole = 'admin' | 'readonly'

/**
 * 判定令牌所属角色；无匹配返回 null（交给中间件按未授权处理）。
 * 管理员优先判定：运维若误把两个文件配成同一个值，按管理员处理（宁宽勿错杀）。
 */
export function resolveTokenRole(provided: string): AdminRole | null {
    if (!provided) return null
    if (safeEqual(provided, resolveAdminToken())) return 'admin'
    const readonlyToken = resolveReadonlyToken()
    if (readonlyToken && safeEqual(provided, readonlyToken)) return 'readonly'
    return null
}

/** 定长比较，避免按字符短路造成的时序侧信道 */
export function safeEqual(a: string, b: string): boolean {
    const bufA = Buffer.from(a)
    const bufB = Buffer.from(b)
    if (bufA.length !== bufB.length) return false
    return crypto.timingSafeEqual(bufA, bufB)
}
