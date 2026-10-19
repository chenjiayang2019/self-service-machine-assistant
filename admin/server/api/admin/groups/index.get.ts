import { listDeviceGroups } from '../../../utils/store-groups'

// 分组列表（不含软删）+ 每组设备数
export default defineEventHandler(() => {
  return { code: 0, data: { groups: listDeviceGroups() } }
})
