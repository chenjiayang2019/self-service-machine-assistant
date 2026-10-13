import { recordUpgradeReport } from '../../../utils/store'

// 终端升级执行结果上报（阶段：check/download/install/verify/rollback）
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  if (!body?.deviceId || !body?.taskId) {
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
