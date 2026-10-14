import { listNginxReportsForTask } from '../../../utils/store'

// 某任务的终端上报明细（用于展开查看执行过程）
export default defineEventHandler((event) => {
  const query = getQuery(event)
  const taskId = String(query.taskId ?? '')
  if (!taskId) {
    return { code: 400, message: 'taskId is required' }
  }
  return { code: 0, data: { reports: listNginxReportsForTask(taskId) } }
})
