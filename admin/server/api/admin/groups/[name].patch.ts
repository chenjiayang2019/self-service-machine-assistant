import { fail } from '../../../utils/http-error'
import { updateDeviceGroupInfo } from '../../../utils/store-groups'

// 改名 / 改备注。改名会同步更新 devices.group_name（设备是逻辑归属，不复制）
export default defineEventHandler(async (event) => {
  const name = decodeURIComponent(String(event.context.params?.name ?? ''))
  if (!name) throw fail(400, '缺少分组名')

  const body = await readBody<Record<string, any>>(event)
  const r = updateDeviceGroupInfo(name, { name: body?.name, note: body?.note })
  if (!r.ok) throw fail(400, r.error ?? '更新分组失败')
  return { code: 0, data: r }
})
