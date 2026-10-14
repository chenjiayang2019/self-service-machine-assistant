import { listSystemTasksWithStats } from '../../../utils/store'

// 系统管理任务列表 + 执行结果看板
export default defineEventHandler(() => {
  const tasks = listSystemTasksWithStats()
  return { code: 0, data: { tasks } }
})
