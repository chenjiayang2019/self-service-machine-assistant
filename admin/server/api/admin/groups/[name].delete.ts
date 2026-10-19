import { fail } from '../../../utils/http-error'
import { softDeleteDeviceGroup } from '../../../utils/store-groups'

// 删除分组：**软删**（只写 deleted_at），且组内仍有设备时拒绝。
// 设备记录本身永远不会被删除——移出分组走 PATCH /api/admin/devices/{id} { group: '' }。
export default defineEventHandler((event) => {
  const name = decodeURIComponent(String(event.context.params?.name ?? ''))
  if (!name) throw fail(400, '缺少分组名')

  const r = softDeleteDeviceGroup(name)
  if (!r.ok) throw fail(400, r.error ?? '删除分组失败')
  return { code: 0, data: { name, deleted: true } }
})
