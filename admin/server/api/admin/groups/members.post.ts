import { fail } from '../../../utils/http-error'
import { listDeviceGroupsOf, setDeviceGroups } from '../../../utils/store-groups'

/**
 * 设置一台设备所属的分组集合（一台设备可属于**多个**分组）。
 * body: { deviceId: string, groups: string[] } —— 替换语义：传空数组即移出所有分组。
 * 只改 device_group_members 与 devices.group_name（主分组），**不删除设备记录**。
 */
export default defineEventHandler(async (event) => {
  const body = await readBody<{ deviceId?: string; groups?: string[] }>(event)
  const deviceId = String(body?.deviceId ?? '').trim()
  if (!deviceId) throw fail(400, 'deviceId required')
  if (!Array.isArray(body?.groups)) throw fail(400, 'groups must be an array')

  const before = listDeviceGroupsOf(deviceId)
  const groups = setDeviceGroups(deviceId, body.groups)
  if (groups.length === 0 && before.length === 0) throw fail(404, 'device not found')

  return { code: 0, data: { deviceId, groups } }
})