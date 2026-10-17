import { getConfigVersion, recordStatusReport } from '../../../utils/store'

// 终端定时状态上报（协议 v1）
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  if (!body?.deviceId) {
    // 必须设置**真 HTTP 状态码**：终端只看 IsSuccessStatusCode，
    // 若用「200 + body.code=400」，终端会判定成功 → 静默丢弃、不重试、无日志（极难排查）
    setResponseStatus(event, 400)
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

  // 捎带当前配置版本号：终端随下一次成功上报即可发现配置变更并立即拉取，
  // 复用既有上报请求（零额外流量），把配置生效延迟从「配置轮询周期」降到「上报周期」。
  return { code: 0, configVersion: String(getConfigVersion()) }
})
