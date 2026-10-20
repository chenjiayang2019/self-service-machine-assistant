import { fail } from '../../../utils/http-error'
import { clearAdminOperationLogs } from '../../../utils/store'

// 清理后台操作日志：{ beforeDays } 必须是**显式给出的、≥0 的数字**。
//   beforeDays > 0  → 删除该天数之前的记录
//   beforeDays = 0  → 清空全部（页面上的「清空全部」就是传 0）
//
// 为什么这里要这么啰嗦：原来是 `Number(body?.beforeDays ?? 0)`，而 Number('abc') 是 NaN，
// store 里再 `Number(NaN) || 0` 又变回 0 ⇒ 只要请求里 beforeDays 拼错、漏传、传 null，
// 都会静默走「清空全部」分支。2026-10-20 实测：POST {beforeDays:"abc"} 返回 200 且删掉 105 行。
// 审计日志是合规留痕，宁可 400 也不能猜。
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event).catch((): Record<string, any> => ({}))
  const raw = body?.beforeDays
  const beforeDays = Number(raw)

  if (raw === undefined || raw === null || raw === '' || !Number.isFinite(beforeDays) || beforeDays < 0) {
    throw fail(400, 'beforeDays 必须是 ≥0 的数字（0 表示清空全部）。缺失或非法值会被拒绝，以免误清审计日志。')
  }

  const deleted = clearAdminOperationLogs(beforeDays)
  return { code: 0, data: { deleted, beforeDays } }
})
