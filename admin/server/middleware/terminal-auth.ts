import fs from 'node:fs'
import path from 'node:path'
import { checkTerminalKey } from '../utils/terminalAuth'
import { recordAdminOperation } from '../utils/store'

/**
 * 终端接口统一认证（覆盖**全部** /api/terminal/*）。
 *
 * 两段式灰度（避免一次性强制把存量终端打断）：
 * - **软模式（默认）**：带密钥则严格校验（错误即 401）；**未带密钥放行**，但记一条审计（`终端密钥缺失`），
 *   便于运维从「操作日志」页看清哪些终端还没升级。此时旧终端可继续工作。
 * - **硬模式**：创建 `admin/data/terminal-key-required`（空文件即可）后，**未带密钥一律 401**。
 *   前提：集群内终端均已升级到会发送 X-Terminal-Key 的版本。
 */

const REQUIRED_FLAG = path.join(process.cwd(), 'data', 'terminal-key-required')
const SOFT_WARN_WINDOW_MS = 60_000
const softWarnSeen = new Map<string, number>()

function required(): boolean {
  try { return fs.existsSync(REQUIRED_FLAG) } catch { return false }
}

function shouldLogMissing(deviceId: string, pathname: string): boolean {
  const key = `${deviceId}|${pathname}`
  const now = Date.now()
  const last = softWarnSeen.get(key)
  if (last !== undefined && now - last < SOFT_WARN_WINDOW_MS) return false
  softWarnSeen.set(key, now)
  if (softWarnSeen.size > 2000) {
    for (const [k, ts] of softWarnSeen) if (now - ts > 600_000) softWarnSeen.delete(k)
  }
  return true
}

export default defineEventHandler((event) => {
  const pathname = event.path
  if (!pathname.startsWith('/api/terminal/')) return

  const hasKey = !!String(getHeader(event, 'x-terminal-key') ?? '').trim()
  if (hasKey || required()) {
    // 带密钥（或已切强制）：走严格校验——密钥错误/缺失直接 401
    checkTerminalKey(event)
    return
  }

  // 软模式 + 未带密钥：放行但留痕（限流，避免刷爆审计表）
  const query = getQuery(event)
  const deviceId = String(query.deviceId ?? (event as any).context?.deviceId ?? '-')
  if (shouldLogMissing(deviceId, pathname)) {
    try {
      recordAdminOperation({
        method: String(event.method ?? '').toUpperCase(),
        path: pathname,
        action: '终端密钥缺失（软模式放行）',
        target: deviceId,
        summary: '该终端尚未发送 X-Terminal-Key；全部终端升级后可创建 data/terminal-key-required 切换强制模式',
        ok: true,
        statusCode: 200,
        ip: String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim() || event.node.req.socket?.remoteAddress || ''
      })
    } catch { /* 审计失败不影响业务 */ }
  }
})
