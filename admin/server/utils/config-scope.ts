import { fail } from './http-error'

export type ConfigScope = 'global' | 'device'

/**
 * 解析配置写入 / 删除的作用域。
 *
 * 规则：只接受 `'global'` / `'device'`；**缺省**视为 global（部分调用方不带 scope），
 * 其余任何取值一律 400。
 *
 * 为什么不能写成 `body?.scope === 'device' ? 'device' : 'global'`（set / batch / delete 原来都这么写）：
 * 客户端把 scope 拼错成 `'devcie'` 时不会报错，而是**静默落到全局** —— 一条本该只写给单台设备的
 * 配置会被下发给所有终端。2026-10-20 实测：
 *   POST /api/admin/config/set {scope:"devcie", deviceId:"SM-TEST", key:"reporting.deviceName", value:"..."}
 *   → 200，且读回时该值出现在 global 层（所有终端下次拉取都会被改名）。
 * 这类「猜一个默认值」比直接报错危险得多，所以宁可 400。
 */
export function parseConfigScope(rawScope: unknown, body: Record<string, any> | undefined) {
  const deviceId = String(body?.deviceId ?? '').trim()

  if (rawScope !== undefined && rawScope !== null && rawScope !== 'global' && rawScope !== 'device') {
    throw fail(
      400,
      `scope 只能是 global / device（收到 ${JSON.stringify(rawScope)}）。未知取值会被拒绝，以免把单台设备的配置误发给全部终端。`
    )
  }

  const scope: ConfigScope = rawScope === 'device' ? 'device' : 'global'
  if (scope === 'device' && !deviceId) {
    throw fail(400, '按设备下发需要提供 deviceId')
  }
  return { scope, deviceId }
}
