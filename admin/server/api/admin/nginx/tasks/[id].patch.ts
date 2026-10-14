import { cancelNginxTask } from '../../../../utils/store'

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 取消 nginx 任务：终端不再拉取该任务（防止失败任务被无限重试）
export default defineEventHandler(async (event) => {
  const id = String(event.context.params?.id ?? '')
  if (!id) {
    throw fail(400, '缺少任务 id')
  }

  const body = await readBody<Record<string, any>>(event).catch(() => ({}))
  const action = String(body?.action ?? 'cancel')
  if (action !== 'cancel') {
    throw fail(400, `不支持的操作：${action}`)
  }

  const ok = cancelNginxTask(id)
  if (!ok) {
    throw fail(404, '任务不存在或已非激活状态')
  }
  return { code: 0, data: { id, status: 'cancelled' } }
})
