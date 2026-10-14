import { listNginxTasksWithStats } from '../../../utils/store'

// nginx 任务列表 + 执行结果看板
export default defineEventHandler(() => {
  const tasks = listNginxTasksWithStats()
  return { code: 0, data: { tasks } }
})
