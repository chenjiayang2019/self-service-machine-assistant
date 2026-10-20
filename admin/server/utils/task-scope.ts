import { fail } from './http-error'

export type TaskScopeType = 'all' | 'deviceIds' | 'groups'

/**
 * 解析任务下发范围类型（升级 / 前端命令 / 前端配置 / 前端包 / 系统命令 五处共用）。
 *
 * 规则：必须是 `all` / `deviceIds` / `groups` 之一，**缺失也拒绝**。
 *
 * 为什么不能写成 `['all','deviceIds','groups'].includes(body?.scopeType) ? body?.scopeType : 'all'`
 * （五个接口原来都这么写）：客户端把 `scopeType` 拼成 `'group'` / `'devices'`、或者干脆忘了传，
 * 都不会报错，而是**静默按「全部终端」下发**。对 `reboot` / `shutdown` 这类命令，
 * 一个拼写错误就等于让整个机群重启/关机。2026-10-20 统一改成显式校验。
 *
 * 已知调用方（页面、admin/scripts/e2e-upgrade-test.ps1）都显式传值，收紧不会影响正常使用。
 */
export function parseTaskScopeType(raw: unknown): TaskScopeType {
  if (raw === undefined || raw === null || raw === '') {
    throw fail(
      400,
      'scopeType 必填：all / deviceIds / groups。缺失一律拒绝，避免默认按「全部终端」下发（重启、关机等命令影响面太大）。'
    )
  }
  if (raw !== 'all' && raw !== 'deviceIds' && raw !== 'groups') {
    throw fail(
      400,
      `scopeType 只能是 all / deviceIds / groups（收到 ${JSON.stringify(raw)}）。拼错不会再被当成「全部终端」。`
    )
  }
  return raw
}
