import { listDevices } from '../../utils/store'

// 终端设备台账（含最新状态）
export default defineEventHandler(() => {
  const devices = listDevices()
  return {
    code: 0,
    data: {
      total: devices.length,
      online: devices.filter(d => d.online).length,
      devices
    }
  }
})
