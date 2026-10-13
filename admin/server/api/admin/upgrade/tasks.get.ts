import { listTasksWithStats } from '../../../utils/store'

// 升级任务列表 + 执行结果看板
export default defineEventHandler(() => {
  const tasks = listTasksWithStats()
  return { code: 0, data: { tasks } }
})
