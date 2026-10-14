import { findNginxTaskForDevice } from '../../../utils/store'

// 终端拉取 nginx 任务：返回该设备可执行的最高优先级任务（web 差分部署 / config 下发 / command 控制）。
// 契约：{ code:0, data:{ hasTask:true, task:{...} } } 或 { code:0, data:{ hasTask:false } }
export default defineEventHandler((event) => {
  const query = getQuery(event)
  const deviceId = String(query.deviceId ?? '')
  if (!deviceId) {
    return { code: 400, message: 'deviceId is required' }
  }

  const found = findNginxTaskForDevice(deviceId)
  if (!found) {
    return { code: 0, data: { hasTask: false } }
  }

  const { hasTask, ...task } = found

  // 包地址转为绝对地址，终端下载更省心（终端也会按 baseUrl 兜底拼接）
  let packageUrl = task.packageUrl ?? ''
  if (packageUrl && !/^https?:\/\//i.test(packageUrl)) {
    packageUrl = getRequestURL(event).origin + packageUrl
  }

  return {
    code: 0,
    data: {
      hasTask: true,
      task: { ...task, packageUrl }
    }
  }
})
