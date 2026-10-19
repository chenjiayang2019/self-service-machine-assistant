import { listDevices } from '../../utils/store'

// 终端设备台账（含最新状态）。默认过滤逻辑删除的设备；?includeDeleted=1 时一并返回（供恢复用）
export default defineEventHandler((event) => {
  const q = String(getQuery(event).includeDeleted ?? '')
  const includeDeleted = q === '1' || q.toLowerCase() === 'true'
  const devices = listDevices(includeDeleted)
  return {
    code: 0,
    data: {
      total: devices.length,
      online: devices.filter(d => d.online).length,
      devices
    }
  }
})
