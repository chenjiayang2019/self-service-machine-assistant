import { fail } from '../../../../utils/http-error'
import { cancelUpgradeTask } from '../../../../utils/store'

// 取消升级任务：终端不再拉取该任务（防止废弃/测试任务被当成"待升级"一直挂着）
export default defineEventHandler(async (event) => {
  const id = String(event.context.params?.id ?? '')
  if (!id) {
    throw fail(400, '缺少任务 id')
  }

  // 空 body 也要能取消：catch 的返回类型必须与 readBody<T> 一致，否则 body 退化成 Record | {} 联合类型
  const body = await readBody<Record<string, any>>(event).catch((): Record<string, any> => ({}))
  const action = String(body?.action ?? 'cancel')
  if (action !== 'cancel') {
    throw fail(400, `不支持的操作：${action}`)
  }

  const ok = cancelUpgradeTask(id)
  if (!ok) {
    throw fail(404, '任务不存在或已非激活状态')
  }
  return { code: 0, data: { id, status: 'cancelled' } }
})
