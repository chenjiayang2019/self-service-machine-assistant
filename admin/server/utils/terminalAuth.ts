import fs from 'node:fs'
import path from 'node:path'
import crypto from 'node:crypto'

/**
 * 终端接口（/api/terminal/*）的共享密钥校验——用于修复「无认证即可伪造上报 / 读取待办任务」。
 *
 * 启用方式（**默认关闭，不影响存量终端**）：在 admin/data/terminal-key 写入一个随机串
 * （或设置环境变量 NUXT_TERMINAL_KEY），并让终端在 settings.xml 的 <TerminalApiKey> 填同一串。
 * 未配置时放行并打一次性警告，便于灰度开启。
 */

const KEY_FILE = path.join(process.cwd(), 'data', 'terminal-key')
const HEADER = 'x-terminal-key'

let cached: string | null | undefined
let warned = false

function resolveKey(): string | null {
  if (cached !== undefined) return cached
  const fromEnv = process.env.NUXT_TERMINAL_KEY?.trim()
  if (fromEnv) {
    cached = fromEnv
    return cached
  }
  try {
    if (fs.existsSync(KEY_FILE)) {
      const v = fs.readFileSync(KEY_FILE, 'utf8').trim()
      cached = v || null
      return cached
    }
  } catch {
    // 读不到视为未配置
  }
  cached = null
  return cached
}

function safeEqual(a: string, b: string): boolean {
  const x = Buffer.from(a)
  const y = Buffer.from(b)
  if (x.length !== y.length) return false
  return crypto.timingSafeEqual(x, y)
}

/** 通过则返回；否则**抛出 401**（真正设置 HTTP 状态码，而不是 200 + body.code） */
export function checkTerminalKey(event: any): void {
  const expected = resolveKey()
  if (!expected) {
    if (!warned) {
      warned = true
      console.warn('[terminal-auth] 未配置 data/terminal-key，终端接口暂未校验（存在伪造上报风险；建议尽快配置并同步到终端 settings.xml 的 TerminalApiKey）')
    }
    return
  }

  const provided = String(getHeader(event, HEADER) ?? '').trim()
  if (provided && safeEqual(provided, expected)) return

  throw createError({
    statusCode: 401,
    statusMessage: 'Unauthorized',
    data: { code: 401, message: '终端密钥无效或缺失（请在终端 settings.xml 配置 TerminalApiKey）' }
  })
}
