import { validateValue } from '../../../utils/configSchema'
import { setConfig } from '../../../utils/store'

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 写入一条终端配置项：scope=global 写入全局默认值，scope=device 写入该设备的覆盖项。
// 写入后配置版本号自增，终端在下一次拉取时生效。
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  const scope = body?.scope === 'device' ? 'device' : 'global'
  const deviceId = String(body?.deviceId ?? '').trim()
  const key = String(body?.key ?? '').trim()

  if (scope === 'device' && !deviceId) {
    throw fail(400, '按设备下发需要提供 deviceId')
  }
  if (!key) {
    throw fail(400, 'key 不能为空')
  }

  const result = validateValue(key, body?.value)
  if (!result.ok) {
    throw fail(400, result.error)
  }

  const version = setConfig(scope, deviceId, key, result.value)
  return { code: 0, data: { version, scope, key, value: result.value } }
})
