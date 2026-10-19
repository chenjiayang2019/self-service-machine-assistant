import { findNginxTaskForDevice, findSystemTaskForDevice } from '../../utils/store'

/**
 * 统一的「取任务」端点：插件按 kind 声明自己是谁，拿到的**契约与旧端点完全一致**
 * （`{ code:0, data:{ hasTask, kind, task } }` 或 `{ code:0, data:{ hasTask:false, kind } }`）。
 *
 * 存在理由：升级/前端/系统三类任务此前各有一个取任务端点，插件里各写一份拼 URL、解析、重试的逻辑。
 * 统一后插件只需 `?kind=xxx`，取任务的**形状**只有一份契约；旧端点保留（已在网的旧终端还要用）。
 */
export default defineEventHandler((event) => {
  const query = getQuery(event)
  const deviceId = String(query.deviceId ?? '').trim()
  const kind = String(query.kind ?? '').toLowerCase().trim()

  if (!deviceId) {
    return { code: 400, message: 'deviceId is required' }
  }
  if (kind !== 'nginx' && kind !== 'system') {
    return { code: 400, message: 'kind 需为 nginx / system' }
  }

  const found = kind === 'nginx' ? findNginxTaskForDevice(deviceId) : findSystemTaskForDevice(deviceId)
  if (!found) {
    return { code: 0, data: { hasTask: false, kind } }
  }

  const { hasTask, ...task } = found

  // 包地址转为绝对地址（仅 nginx 的 web 任务有；终端也会按 baseUrl 兜底拼接）
  const anyTask = task as Record<string, any>
  let packageUrl = String(anyTask.packageUrl ?? '')
  if (packageUrl && !/^https?:\/\//i.test(packageUrl)) {
    packageUrl = getRequestURL(event).origin + packageUrl
    anyTask.packageUrl = packageUrl
  }

  return { code: 0, data: { hasTask: true, kind, task: anyTask } }
})
