import { fail } from '../../../utils/http-error'
import { createDeviceGroup } from '../../../utils/store-groups'

// 新建分组（可建空分组；同名软删记录视为恢复）
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  const name = String(body?.name ?? '').trim()
  const note = String(body?.note ?? '').trim()

  const r = createDeviceGroup(name, note)
  if (!r.ok) throw fail(400, r.error ?? '创建分组失败')
  return { code: 0, data: { name } }
})
