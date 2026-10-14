import { bulkSetGroup } from '../../../utils/store'

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 批量设置分组（设备列表页勾选后一键归入/移出某分组）
export default defineEventHandler(async (event) => {
  const body = await readBody<{ deviceIds?: string[]; group?: string }>(event)
  const deviceIds = Array.isArray(body?.deviceIds)
    ? body.deviceIds.map(String).filter(Boolean)
    : []
  if (deviceIds.length === 0) throw fail(400, 'deviceIds required')

  const group = typeof body?.group === 'string' ? body.group.trim() : ''
  const updated = bulkSetGroup(deviceIds, group)
  return { code: 0, data: { updated } }
})
