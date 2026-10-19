import { fail } from '../../../utils/http-error'
import { restoreDevices, softDeleteDevices } from '../../../utils/store-devices'

/**
 * 设备的批量**逻辑删除 / 恢复**。
 * 只改 `devices.deleted_at`：不删设备行、不删上报历史、不影响该终端后续上报
 * （上报 upsert 只更新 last_seen/app_version/latest_report，不会清 deleted_at）。
 * body: { deviceIds: string[], restore?: boolean }
 */
export default defineEventHandler(async (event) => {
  const body = await readBody<{ deviceIds?: string[]; restore?: boolean }>(event)
  const deviceIds = Array.isArray(body?.deviceIds) ? body.deviceIds.map(String).filter(Boolean) : []
  if (deviceIds.length === 0) throw fail(400, 'deviceIds required')

  const restore = !!body?.restore
  const updated = restore ? restoreDevices(deviceIds) : softDeleteDevices(deviceIds)
  return { code: 0, data: { updated, restore } }
})
