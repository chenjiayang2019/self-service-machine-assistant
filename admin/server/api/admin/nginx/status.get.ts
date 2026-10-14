import { listDevices } from '../../../utils/store'

// 各终端 nginx 插件状态（来自状态上报的 nginx 模块 detail）
export default defineEventHandler(() => {
  const devices = listDevices().map(d => {
    const mod = d.modules?.find(m => m.name === 'nginx')
    return {
      deviceId: d.deviceId,
      group: d.group,
      online: d.online,
      lastSeen: d.lastSeen,
      nginx: mod ? { status: mod.status, ...(mod.detail ?? {}) } : null
    }
  })
  return { code: 0, data: { devices } }
})
