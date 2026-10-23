import { fail } from '../../../utils/http-error'
import { parseTaskScopeType } from '../../../utils/task-scope'
import { createSystemTask, type SystemTask } from '../../../utils/store'
import { resolveAdminToken, safeEqual } from '../../../utils/admin-token'

const ACTIONS = ['restart-program', 'reboot', 'shutdown', 'screenshot'] as const

/**
 * 不可逆命令：除常规 Bearer 鉴权外，**必须再提交一次管理令牌**（请求头 X-Confirm-Token）。
 *
 * 为什么要二次验证：Bearer 是登录态，会保存在 Cookie 里长达 12 小时。
 * 运维在工位登录后走开没锁屏，任何人点两下就能把整批自助机断电——而关机后不会自动开机，
 * 需要人到现场（或带外方式）才能恢复。所以「有会话」不等于「有权执行不可逆操作」。
 *
 * 校验只放在服务端：前端弹窗只是交互引导，绕过它直接打接口同样会被拦下。
 */
const IRREVERSIBLE = new Set(['reboot', 'shutdown'])

// 发布系统命令任务：restart-program（重启自助机程序）/ reboot（系统重启）/ shutdown（关机）
// 命令仅在终端空闲时执行，不支持强制（force 恒为 false）。
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  const action = String(body?.action ?? '').trim().toLowerCase()
  if (!ACTIONS.includes(action as any)) {
    throw fail(400, `action 需为 ${ACTIONS.join(' / ')} 之一`)
  }

  // scopeType 必填且只能是 all/deviceIds/groups：拼错不再静默按「全部终端」下发（见 utils/task-scope.ts）
  // 注意顺序：**参数格式校验必须排在二次令牌之前**。否则「scopeType 写错」会先返回 403，
  // 调用方会误以为是自己令牌不对，而实际是参数问题（接口契约测试已按 400 锁定这条）。
  // 截图是精准诊断动作，只允许单台下发（防止误触对全部终端连拍）。
  if (action === 'screenshot' && body?.scopeType !== 'deviceIds')
  {
    throw fail(400, '远程截屏仅支持「指定设备」范围（单台下发）')
  }
  const scopeType = parseTaskScopeType(body?.scopeType)
  const deviceIds = Array.isArray(body?.deviceIds) ? body.deviceIds.map(String).filter(Boolean) : []
  const groups = Array.isArray(body?.groups) ? body.groups.map(String).filter(Boolean) : []
  if (scopeType === 'deviceIds' && deviceIds.length === 0) {
    throw fail(400, '指定终端范围需要提供 deviceIds')
  }
  if (scopeType === 'groups' && groups.length === 0) {
    throw fail(400, '分组范围需要提供 groups')
  }

  // 二次令牌校验：restart-program 只重启程序（可自愈），不要求；reboot/shutdown 必须。
  if (IRREVERSIBLE.has(action)) {
    const confirm = String(getHeader(event, 'x-confirm-token') ?? '').trim()
    if (!confirm) {
      throw fail(403, '关机/系统重启需要二次输入管理令牌')
    }
    if (!safeEqual(confirm, resolveAdminToken())) {
      throw fail(403, '管理令牌不正确，命令未下发')
    }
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
