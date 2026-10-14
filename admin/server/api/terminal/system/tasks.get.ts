import { findSystemTaskForDevice } from '../../../utils/store'

// 终端拉取系统命令任务：返回该设备可执行的命令任务（restart-program / reboot / shutdown）。
// 契约：{ code:0, data:{ hasTask:true, task:{...} } } 或 { code:0, data:{ hasTask:false } }
export default defineEventHandler((event) => {
  const query = getQuery(event)
  const deviceId = String(query.deviceId ?? '')
  if (!deviceId) {
    return { code: 400, message: 'deviceId is required' }
  }

  const found = findSystemTaskForDevice(deviceId)
  if (!found) {
    return { code: 0, data: { hasTask: false } }
  }

  const { hasTask, ...task } = found

  return {
    code: 0,
    data: {
      hasTask: true,
      task
    }
  }
})
