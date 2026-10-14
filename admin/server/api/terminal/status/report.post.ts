import { recordStatusReport } from '../../../utils/store'

// 终端定时状态上报（协议 v1）
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  if (!body?.deviceId) {
    return { code: 400, message: 'deviceId is required' }
  }

  recordStatusReport({
    protocolVersion: body.protocolVersion ?? '1.0',
    deviceId: String(body.deviceId),
    deviceName: body.deviceName ? String(body.deviceName) : undefined,
    appVersion: body.appVersion,
    timestamp: body.timestamp ?? new Date().toISOString(),
    seq: Number(body.seq ?? 0),
    system: body.system ?? {},
    modules: Array.isArray(body.modules) ? body.modules : []
  })

  return { code: 0 }
})
