import { fail } from '../../../utils/http-error'
import { parseTaskScopeType } from '../../../utils/task-scope'
import { createNginxTask, type NginxTask } from '../../../utils/store'

const ACTIONS = ['reload', 'restart', 'start', 'stop'] as const

// 发布 nginx 控制命令任务：reload（热加载）/ restart（重启）/ start / stop
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  const action = String(body?.action ?? '').trim().toLowerCase()
  if (!ACTIONS.includes(action as any)) {
    throw fail(400, `action 需为 ${ACTIONS.join(' / ')} 之一`)
  }

  // scopeType 必填且只能是 all/deviceIds/groups：拼错不再静默按「全部终端」下发（见 utils/task-scope.ts）
  const scopeType = parseTaskScopeType(body?.scopeType)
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
