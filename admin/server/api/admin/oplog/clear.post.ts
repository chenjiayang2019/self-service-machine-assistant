import { clearAdminOperationLogs } from '../../../utils/store'

// 清理后台操作日志：{ beforeDays } >0 删除该天数之前的记录，<=0 清空全部。返回删除条数。
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event).catch(() => ({} as Record<string, any>))
  const beforeDays = Number(body?.beforeDays ?? 0)

  const deleted = clearAdminOperationLogs(beforeDays)
  return { code: 0, data: { deleted, beforeDays } }
})
