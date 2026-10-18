import { takeDispatchedLogTasks } from '../../../utils/store'
import { checkTerminalKey } from '../../../utils/terminalAuth'

// 终端轮询日志采集任务：返回该设备待办任务并**原子置为 dispatched**（避免 20s 轮询重复投递同一任务）。
// 认证：配置了 data/terminal-key 时校验 X-Terminal-Key（防未授权读取待办任务/文件名）。
export default defineEventHandler((event) => {
  checkTerminalKey(event)

  const query = getQuery(event)
  const deviceId = String(query.deviceId ?? '').trim()
  if (!deviceId) {
    setResponseStatus(event, 400)
    return { code: 400, message: 'deviceId is required' }
  }

  return { code: 0, data: takeDispatchedLogTasks(deviceId, 5) }
})
