import { findUpgradeForDevice } from '../../../utils/store'

// 终端版本检测：返回范围内最高版本的可升级任务
export default defineEventHandler((event) => {
  const query = getQuery(event)
  const deviceId = String(query.deviceId ?? '')
  const currentVersion = String(query.currentVersion ?? '0.0.0')
  if (!deviceId) {
    return { code: 400, message: 'deviceId is required' }
  }

  const task = findUpgradeForDevice(deviceId, currentVersion)
  if (!task) {
    return { code: 0, data: { hasUpdate: false } }
  }

  const packageUrl = /^https?:\/\//i.test(task.packageUrl)
    ? task.packageUrl
    : getRequestURL(event).origin + task.packageUrl

  return {
    code: 0,
    data: {
      hasUpdate: true,
      taskId: task.id,
      version: task.version,
      packageUrl,
      sha256: task.sha256 ?? '',
      size: task.size ?? 0,
      window: task.window ?? {},
      forceUpgrade: task.forceUpgrade
    }
  }
})
