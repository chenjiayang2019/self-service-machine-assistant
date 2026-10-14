import { recordSystemReport } from '../../../utils/store'

// 终端系统命令任务执行结果上报（stage：command（下发）/ verify（启动补报确认））
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  if (!body?.deviceId || !body?.taskId) {
    return { code: 400, message: 'deviceId and taskId are required' }
  }

  recordSystemReport({
    deviceId: String(body.deviceId),
    taskId: String(body.taskId),
    type: body.type,
    stage: String(body.stage ?? 'unknown'),
    result: String(body.result ?? 'unknown'),
    message: body.message
  })

  return { code: 0 }
})
