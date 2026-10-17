import { getConfigVersion, getEffectiveConfigForDevice } from '../../utils/store'

// 终端拉取配置项：返回该设备的有效配置（设备覆盖 > 全局默认，均未配置的键由终端回退本地）。
// 契约：{ code:0, data:{ configVersion, items:{...}, pluginItems:{...} } }
//
// 条件返回（省流量/省解析）：终端每轮都带 configVersion。若与控制中心当前版本一致，
// 只回 { configVersion, notModified:true }，不再传输全量 items/pluginItems——
// 轮询的绝大多数轮次本就没有变更，这一条把每台终端的每轮响应从全量降到约 30 字节。
export default defineEventHandler((event) => {
  const query = getQuery(event)
  const deviceId = String(query.deviceId ?? '')
  if (!deviceId) {
    setResponseStatus(event, 400)
    return { code: 400, message: 'deviceId is required' }
  }

  const currentVersion = getConfigVersion()
  const clientVersion = String(query.configVersion ?? '').trim()

  // 条件返回必须由终端显式声明（conditional=1）才启用：
  // 旧版终端不认识 notModified，若对它也回轻量响应，会被误判成「配置为空」。
  const supportsConditional = String(query.conditional ?? '') === '1'

  if (supportsConditional && clientVersion && clientVersion === String(currentVersion)) {
    return {
      code: 0,
      data: {
        configVersion: String(currentVersion),
        notModified: true
      }
    }
  }

  const effective = getEffectiveConfigForDevice(deviceId)
  return {
    code: 0,
    data: {
      configVersion: effective.version,
      items: effective.items,
      pluginItems: effective.pluginItems
    }
  }
})
