import { getDeviceDetail } from '../../../utils/store'

// 单台设备详情（最新状态 + 近期上报历史）
export default defineEventHandler((event) => {
  const deviceId = getRouterParam(event, 'id')
  const device = getDeviceDetail(deviceId ?? '')
  if (!device) {
    return { code: 404, message: 'device not found' }
  }
  return { code: 0, data: device }
})
