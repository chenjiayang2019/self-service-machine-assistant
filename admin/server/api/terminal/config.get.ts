import { getEffectiveConfigForDevice } from '../../utils/store'

// 终端拉取配置项：返回该设备的有效配置（设备覆盖 > 全局默认，均未配置的键由终端回退本地）。
// 契约：{ code:0, data:{ configVersion, items:{...}, pluginItems:{...} } }
export default defineEventHandler((event) => {
  const query = getQuery(event)
  const deviceId = String(query.deviceId ?? '')
  if (!deviceId) {
    return { code: 400, message: 'deviceId is required' }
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
