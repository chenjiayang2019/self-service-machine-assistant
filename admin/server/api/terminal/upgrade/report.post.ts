import { recordUpgradeReport } from '../../../utils/store'

// 终端升级执行结果上报（阶段：check/download/install/verify/rollback）
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  if (!body?.deviceId || !body?.taskId) {
    // 真状态码：终端只看 IsSuccessStatusCode，用「200 + body.code=400」会把失败伪装成成功
    setResponseStatus(event, 400)
    return { code: 400, message: 'deviceId and taskId are required' }
  }

  recordUpgradeReport({
    deviceId: String(body.deviceId),
    taskId: String(body.taskId),
    version: body.version,
    stage: String(body.stage ?? 'unknown'),
    result: String(body.result ?? 'unknown'),
    message: body.message
  })

  return { code: 0 }
})
