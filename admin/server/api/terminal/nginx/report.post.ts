import { recordNginxReport } from '../../../utils/store'

// 终端 nginx 任务执行结果上报（stage：download/configuring/install/command）
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  if (!body?.deviceId || !body?.taskId) {
    return { code: 400, message: 'deviceId and taskId are required' }
  }

  recordNginxReport({
    deviceId: String(body.deviceId),
    taskId: String(body.taskId),
    type: body.type,
    stage: String(body.stage ?? 'unknown'),
    result: String(body.result ?? 'unknown'),
    message: body.message
  })

  return { code: 0 }
})
