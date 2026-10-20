import { listDevices } from '../../../utils/store'

// 各终端 nginx 插件状态（来自状态上报的 nginx 模块 detail）
export default defineEventHandler(() => {
  const devices = listDevices().map(d => {
    const mod = d.modules?.find(m => m.name === 'nginx')
    return {
      deviceId: d.deviceId,
      group: d.group,
      // 页面按 groups 渲染分组标签：只传主分组 group 会让这一列恒显示「-」（设备明明在组里）
      groups: d.groups ?? [],
      online: d.online,
      lastSeen: d.lastSeen,
      nginx: mod ? { status: mod.status, ...(mod.detail ?? {}) } : null
    }
  })
  return { code: 0, data: { devices } }
})
