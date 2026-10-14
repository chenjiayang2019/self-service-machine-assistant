import { createNginxTask, type NginxTask } from '../../../utils/store'

const ACTIONS = ['reload', 'restart', 'start', 'stop'] as const

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 发布 nginx 控制命令任务：reload（热加载）/ restart（重启）/ start / stop
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  const action = String(body?.action ?? '').trim().toLowerCase()
  if (!ACTIONS.includes(action as any)) {
    throw fail(400, `action 需为 ${ACTIONS.join(' / ')} 之一`)
  }

  const scopeType = ['all', 'deviceIds', 'groups'].includes(body?.scopeType) ? body.scopeType : 'all'
  const deviceIds = Array.isArray(body?.deviceIds) ? body.deviceIds.map(String).filter(Boolean) : []
  const groups = Array.isArray(body?.groups) ? body.groups.map(String).filter(Boolean) : []
  if (scopeType === 'deviceIds' && deviceIds.length === 0) {
    throw fail(400, '指定终端范围需要提供 deviceIds')
  }
  if (scopeType === 'groups' && groups.length === 0) {
    throw fail(400, '分组范围需要提供 groups')
  }

  const task: NginxTask = {
    id: `NGO${Date.now().toString().slice(-8)}${Math.floor(Math.random() * 90 + 10)}`,
    type: 'command',
    version: `cmd-${action}-${Date.now()}`,
    action: action as NginxTask['action'],
    scope: {
      type: scopeType,
      deviceIds: scopeType === 'deviceIds' ? deviceIds : undefined,
      groups: scopeType === 'groups' ? groups : undefined
    },
    force: !!body?.force,
    status: 'active',
    createdAt: new Date().toISOString()
  }

  createNginxTask(task)
  return { code: 0, data: task }
})
