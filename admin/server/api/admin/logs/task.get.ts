import { getLogTask } from '../../../utils/store'

// 查询日志采集任务的状态与结果（供页面轮询）
export default defineEventHandler((event) => {
  const query = getQuery(event)
  const id = String(query.id ?? '').trim()
  if (!id) {
    return { code: 400, message: 'id is required' }
  }

  const task = getLogTask(id)
  if (!task) {
    return { code: 404, message: '任务不存在' }
  }
  return { code: 0, data: task }
})
