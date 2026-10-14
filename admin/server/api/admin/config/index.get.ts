import { CONFIG_GROUPS, CONFIG_KEYS } from '../../../utils/configSchema'
import { getConfigVersion, listDeviceConfigAll, listGlobalConfig } from '../../../utils/store'

// 终端配置下发：读取全局默认值、各设备覆盖项与当前配置版本号（供管理页面渲染）
export default defineEventHandler(() => {
  return {
    code: 0,
    data: {
      version: getConfigVersion(),
      schema: { groups: CONFIG_GROUPS, keys: CONFIG_KEYS },
      global: listGlobalConfig(),
      devices: listDeviceConfigAll()
    }
  }
})
