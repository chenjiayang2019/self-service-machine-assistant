import { deleteConfig } from '../../../utils/store'

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 删除一条终端配置项：删除后终端回退为「全局默认（若有）> 本地配置」。
// 删除后配置版本号自增，终端在下一次拉取时生效。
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

  const version = deleteConfig(scope, deviceId, key)
  return { code: 0, data: { version, scope, key } }
})
