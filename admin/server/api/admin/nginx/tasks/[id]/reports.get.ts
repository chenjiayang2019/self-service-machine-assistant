import { listNginxDeviceResults } from '../../../../../utils/store'

// 某 nginx 任务的设备明细（每设备最新一条），供看板「触达/成功/失败」数字点击展开
export default defineEventHandler((event) => {
  const taskId = getRouterParam(event, 'id') ?? ''
  if (!taskId) {
    return { code: 400, message: 'taskId is required' }
  }
  return { code: 0, data: { devices: listNginxDeviceResults(taskId) } }
})
