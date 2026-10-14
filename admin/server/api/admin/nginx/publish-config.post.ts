import { createNginxTask, saveNginxConfig, type NginxTask } from '../../../utils/store'

const MAX_CONFIG_SIZE = 512 * 1024

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 发布 nginx 配置任务：保存配置快照（供可视化编辑基线），创建 config 类型任务
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  const configText = String(body?.configText ?? '')

  if (!configText.trim()) {
    throw fail(400, 'configText 不能为空')
  }
  if (Buffer.byteLength(configText, 'utf8') > MAX_CONFIG_SIZE) {
    throw fail(413, '配置文件超过 512 KiB 大小限制')
  }

  // 轻量提示（不阻断发布）：终端会以 nginx -t 做权威校验，失败会自动保留旧配置
  const warnings: string[] = []
  if (!/server\s*\{/.test(configText)) warnings.push('配置中未发现 server 块，请确认是否为完整配置')
  if (!/\blisten\b/.test(configText)) warnings.push('配置中未发现 listen 指令，nginx 可能无法对外提供服务')

  const scopeType = ['all', 'deviceIds', 'groups'].includes(body?.scopeType) ? body.scopeType : 'all'
  const deviceIds = Array.isArray(body?.deviceIds) ? body.deviceIds.map(String).filter(Boolean) : []
  const groups = Array.isArray(body?.groups) ? body.groups.map(String).filter(Boolean) : []
  if (scopeType === 'deviceIds' && deviceIds.length === 0) {
    throw fail(400, '指定终端范围需要提供 deviceIds')
  }
  if (scopeType === 'groups' && groups.length === 0) {
    throw fail(400, '分组范围需要提供 groups')
  }

  const note = body?.note ? String(body.note) : undefined

  const task: NginxTask = {
    id: `NGC${Date.now().toString().slice(-8)}${Math.floor(Math.random() * 90 + 10)}`,
    type: 'config',
    version: body?.version ? String(body.version).trim() : `cfg-${Date.now()}`,
    configText,
    scope: {
      type: scopeType,
      deviceIds: scopeType === 'deviceIds' ? deviceIds : undefined,
      groups: scopeType === 'groups' ? groups : undefined
    },
    force: !!body?.force,
    status: 'active',
    createdAt: new Date().toISOString()
  }

  saveNginxConfig(configText, note)
  createNginxTask(task)
  return { code: 0, data: { task, warnings } }
})
