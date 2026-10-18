import { completeLogTask, trimLogTasks } from '../../../utils/store'
import { checkTerminalKey } from '../../../utils/terminalAuth'

// 终端回传日志任务结果。
// 认证：配置了 data/terminal-key 时校验 X-Terminal-Key（防**未授权伪造上报**）；
// 归属：completeLogTask 带 device_id 条件，只有任务归属设备能写入。
export default defineEventHandler(async (event) => {
  checkTerminalKey(event)

  const body = await readBody<Record<string, any>>(event)
  const taskId = String(body?.taskId ?? '').trim()
  const deviceId = String(body?.deviceId ?? '').trim()
  if (!taskId || !deviceId) {
    return { code: 400, message: 'taskId/deviceId are required' }
  }

  const ok = body?.ok === true
  const payload = JSON.stringify(body?.payload ?? {})
  if (payload.length > 2 * 1024 * 1024) {
    return { code: 413, message: '结果过大（上限 2 MiB）' }
  }

  const done = completeLogTask(taskId, deviceId, ok, payload, String(body?.message ?? ''))
  if (!done) {
    return { code: 404, message: '任务不存在或不属于该设备' }
  }

  try { trimLogTasks(200) } catch { /* 清理失败不影响结果 */ }
  return { code: 0 }
})
