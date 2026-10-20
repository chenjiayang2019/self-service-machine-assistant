import { listDevices } from '../../../utils/store'

// 各终端系统管理插件状态（来自状态上报的 sysmgr 模块 detail）
// 注意：模块名为 sysmgr（主程序的 system 模块名已被占用，不能混用）。
export default defineEventHandler(() => {
  const devices = listDevices().map(d => {
    const mod = d.modules?.find(m => m.name === 'sysmgr')
    return {
      deviceId: d.deviceId,
      group: d.group,
      // 页面按 groups 渲染分组标签：只传主分组 group 会让这一列恒显示「-」（设备明明在组里）
      groups: d.groups ?? [],
      online: d.online,
      lastSeen: d.lastSeen,
      sysmgr: mod ? { status: mod.status, ...(mod.detail ?? {}) } : null
    }
  })
  return { code: 0, data: { devices } }
})
