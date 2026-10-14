import { listDeviceReports } from '../../../../utils/store'

// 单台设备历史上报日志（分页）
export default defineEventHandler((event) => {
  const deviceId = getRouterParam(event, 'id') ?? ''
  if (!deviceId) {
    return { code: 400, message: 'deviceId is required' }
  }

  const query = getQuery(event)
  const page = Number(query.page ?? 1)
  const pageSize = Number(query.pageSize ?? 20)

  return { code: 0, data: listDeviceReports(deviceId, page, pageSize) }
})
