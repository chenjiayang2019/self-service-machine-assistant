import { createSystemTask, type SystemTask } from '../../../utils/store'

const ACTIONS = ['restart-program', 'reboot', 'shutdown'] as const

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 发布系统命令任务：restart-program（重启自助机程序）/ reboot（系统重启）/ shutdown（关机）
// 命令仅在终端空闲时执行，不支持强制（force 恒为 false）。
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

  const task: SystemTask = {
    id: `SYO${Date.now().toString().slice(-8)}${Math.floor(Math.random() * 90 + 10)}`,
    type: 'command',
    version: `cmd-${action}-${Date.now()}`,
    action: action as SystemTask['action'],
    scope: {
      type: scopeType,
      deviceIds: scopeType === 'deviceIds' ? deviceIds : undefined,
      groups: scopeType === 'groups' ? groups : undefined
    },
    force: false,
    status: 'active',
    createdAt: new Date().toISOString()
  }

  createSystemTask(task)
  return { code: 0, data: task }
})
