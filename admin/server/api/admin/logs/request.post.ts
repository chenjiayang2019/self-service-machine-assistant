import { createLogTask, getLogTask } from '../../../utils/store'

const KINDS = new Set(['inventory', 'file'])
// 与终端侧 LogCatalog.NameRegex 同规则：纯文件名、无路径分隔符（终端还会再做一次白名单校验）
const SAFE_NAME = /^[^\\/:*?"<>|]{1,128}$/

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 后台发起日志采集任务：kind=inventory 列清单，kind=file 取指定文件（终端在下一个轮询周期执行并上传）
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  const deviceId = String(body?.deviceId ?? '').trim()
  const kind = String(body?.kind ?? '').trim()
  const type = body?.type ? String(body.type).trim() : null
  const file = body?.file ? String(body.file).trim() : null

  if (!deviceId) throw fail(400, 'deviceId 不能为空')
  if (!KINDS.has(kind)) throw fail(400, 'kind 需为 inventory 或 file')
  if (kind === 'file') {
    if (!type) throw fail(400, '取文件需要提供 type')
    if (!file || !SAFE_NAME.test(file) || file.includes('..')) {
      throw fail(400, '文件名非法（必须是纯文件名）')
    }
  }

  const id = createLogTask(deviceId, kind, type, file)
  return { code: 0, data: { id, task: getLogTask(id) } }
})
