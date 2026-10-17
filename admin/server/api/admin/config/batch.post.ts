import { validateValue } from '../../../utils/configSchema'
import { setConfigBatch } from '../../../utils/store'

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 「总的下发」：一次提交整张表单（多条配置项）。
// 校验采用「全通过才写入」策略：任一项非法则整体拒绝，避免出现半套配置；
// 全部通过后在同一事务内写入，配置版本号只自增一次（终端只会拉取到最终版本）。
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  const scope = body?.scope === 'device' ? 'device' : 'global'
  const deviceId = String(body?.deviceId ?? '').trim()
  const rawItems = body?.items

  if (scope === 'device' && !deviceId) {
    throw fail(400, '按设备下发需要提供 deviceId')
  }
  if (!rawItems || typeof rawItems !== 'object' || Array.isArray(rawItems)) {
    throw fail(400, 'items 需为 { key: value } 对象')
  }

  const entries: Record<string, any> = {}
  for (const [key, raw] of Object.entries(rawItems)) {
    const result = validateValue(key, raw)
    if (!result.ok) {
      throw fail(400, `「${key}」${result.error}`)
    }
    entries[key] = result.value
  }

  const count = Object.keys(entries).length
  if (count === 0) {
    throw fail(400, '没有可下发的配置项')
  }

  const version = setConfigBatch(scope, deviceId, entries)
  return { code: 0, data: { version, scope, count, keys: Object.keys(entries) } }
})
