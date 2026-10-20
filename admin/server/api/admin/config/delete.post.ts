import { fail } from '../../../utils/http-error'
import { parseConfigScope } from '../../../utils/config-scope'
import { deleteConfig } from '../../../utils/store'

// 删除一条终端配置项：删除后终端回退为「全局默认（若有）> 本地配置」。
// 删除后配置版本号自增，终端在下一次拉取时生效。
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  // scope 必须是 global / device：拼错时若静默落到 global，会**删掉全局默认值**（比写错更狠）
  const { scope, deviceId } = parseConfigScope(body?.scope, body)
  const key = String(body?.key ?? '').trim()

  if (!key) {
    throw fail(400, 'key 不能为空')
  }

  const version = deleteConfig(scope, deviceId, key)
  return { code: 0, data: { version, scope, key } }
})
