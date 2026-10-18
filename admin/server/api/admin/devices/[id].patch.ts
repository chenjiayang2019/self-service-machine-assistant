import { fail } from '../../../utils/http-error'
import { updateDeviceGroup } from '../../../utils/store'

// 设置单台设备的分组（groups 升级范围的写入口）
export default defineEventHandler(async (event) => {
  const deviceId = getRouterParam(event, 'id')
  if (!deviceId) throw fail(400, 'deviceId required')

  const body = await readBody<{ group?: string }>(event)
  const group = typeof body?.group === 'string' ? body.group.trim() : ''

  const ok = updateDeviceGroup(deviceId, group)
  if (!ok) throw fail(404, 'device not found')
  return { code: 0, data: { deviceId, group } }
})
