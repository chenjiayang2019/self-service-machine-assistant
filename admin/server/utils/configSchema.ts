/**
 * 终端配置下发：可远程管控的配置项清单（与终端 RemoteConfigService 的白名单逐项对应）。
 * 这里是键名与取值范围的唯一契约来源，管理端接口与页面均以此为校验依据。
 */

export type ConfigValueType = 'bool' | 'int' | 'string'

export interface ConfigKeySpec {
  key: string
  group: string
  label: string
  type: ConfigValueType
  min?: number
  max?: number
  maxLength?: number
  /** 需要在前端提示风险的取值（如与主程序端口冲突） */
  warnValues?: number[]
  hint?: string
}

export const CONFIG_GROUPS = ['上报与显示', '远程升级', '通知与安全', '插件配置'] as const

export const CONFIG_KEYS: ConfigKeySpec[] = [
  // 上报与显示
  { key: 'reporting.enabled', group: '上报与显示', label: '状态上报开关', type: 'bool' },
  { key: 'reporting.intervalSec', group: '上报与显示', label: '上报周期（秒）', type: 'int', min: 10, max: 3600 },
  {
    key: 'reporting.deviceName', group: '上报与显示', label: '终端显示名称', type: 'string', maxLength: 64,
    hint: '留空下发可强制清空终端显示名称'
  },
  // 远程升级
  { key: 'upgrade.enabled', group: '远程升级', label: '远程升级开关', type: 'bool' },
  { key: 'upgrade.checkIntervalMin', group: '远程升级', label: '升级检测周期（分钟）', type: 'int', min: 1, max: 1440 },
  // 通知与安全
  { key: 'notification.showConnectionToast', group: '通知与安全', label: '连接状态右下角提示', type: 'bool' },
  { key: 'security.maxPasswordAttempts', group: '通知与安全', label: '密码最大尝试次数', type: 'int', min: 1, max: 20 },
  { key: 'security.lockoutMinutes', group: '通知与安全', label: '密码锁定分钟数', type: 'int', min: 1, max: 1440 },
  { key: 'security.exitGestureCount', group: '通知与安全', label: '退出手势连击次数', type: 'int', min: 1, max: 20 },
  { key: 'security.exitGestureWindowMs', group: '通知与安全', label: '退出手势时间窗（毫秒）', type: 'int', min: 500, max: 60000 },
  // 插件配置：nginx
  { key: 'plugin.nginx.enabled', group: '插件配置', label: 'nginx 插件开关', type: 'bool' },
  {
    key: 'plugin.nginx.port', group: '插件配置', label: 'nginx 监听端口', type: 'int', min: 1, max: 65535,
    warnValues: [8080, 8081], hint: '8080/8081 与主程序 HTTP/WebSocket 端口冲突，会导致 nginx 无法启动'
  },
  { key: 'plugin.nginx.idleMinutes', group: '插件配置', label: 'nginx 空闲阈值（分钟）', type: 'int', min: 1, max: 1440 },
  { key: 'plugin.nginx.checkIntervalSec', group: '插件配置', label: 'nginx 任务检测周期（秒）', type: 'int', min: 5, max: 3600 },
  { key: 'plugin.nginx.autoReloadPage', group: '插件配置', label: '更新后自动刷新页面', type: 'bool' },
  // 插件配置：system
  { key: 'plugin.system.enabled', group: '插件配置', label: '系统管理插件开关', type: 'bool' },
  { key: 'plugin.system.idleMinutes', group: '插件配置', label: '系统管理空闲阈值（分钟）', type: 'int', min: 1, max: 1440 },
  { key: 'plugin.system.checkIntervalSec', group: '插件配置', label: '系统任务检测周期（秒）', type: 'int', min: 5, max: 3600 },
  { key: 'plugin.system.allowShutdown', group: '插件配置', label: '允许执行关机命令', type: 'bool' },
  { key: 'plugin.system.rebootDelaySec', group: '插件配置', label: '系统重启延时（秒）', type: 'int', min: 0, max: 3600 },
  { key: 'plugin.system.shutdownDelaySec', group: '插件配置', label: '关机延时（秒）', type: 'int', min: 0, max: 3600 }
]

export const CONFIG_KEY_MAP: Record<string, ConfigKeySpec> = Object.fromEntries(
  CONFIG_KEYS.map(spec => [spec.key, spec])
)

/** 校验并归一化单个配置值；通过时 value 为可直接下发/存储的类型 */
export function validateValue(key: string, raw: any): { ok: true, value: any } | { ok: false, error: string } {
  const spec = CONFIG_KEY_MAP[key]
  if (!spec) return { ok: false, error: `不受支持的配置项：${key}` }

  switch (spec.type) {
    case 'bool': {
      if (typeof raw === 'boolean') return { ok: true, value: raw }
      if (raw === 'true' || raw === 'false') return { ok: true, value: raw === 'true' }
      return { ok: false, error: '取值需为布尔值' }
    }
    case 'int': {
      const num = typeof raw === 'number' ? raw : Number(raw)
      if (!Number.isInteger(num)) return { ok: false, error: '取值需为整数' }
      if (spec.min !== undefined && num < spec.min) return { ok: false, error: `取值不得小于 ${spec.min}` }
      if (spec.max !== undefined && num > spec.max) return { ok: false, error: `取值不得大于 ${spec.max}` }
      return { ok: true, value: num }
    }
    case 'string': {
      if (typeof raw !== 'string') return { ok: false, error: '取值需为字符串' }
      if (spec.maxLength !== undefined && raw.length > spec.maxLength) {
        return { ok: false, error: `长度不得超过 ${spec.maxLength} 个字符` }
      }
      return { ok: true, value: raw }
    }
  }
  return { ok: false, error: '取值类型不受支持' }
}
