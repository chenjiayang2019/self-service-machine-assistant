// 统一的状态/时间/字节格式化，避免各页面重复实现

const STATUS_BADGE: Record<string, string> = {
  online: 'ok',
  warning: 'warn',
  error: 'err',
  offline: 'off'
}

const STATUS_TEXT: Record<string, string> = {
  online: '在线',
  offline: '离线',
  warning: '告警',
  error: '异常'
}

export const statusBadgeClass = (status?: string) => STATUS_BADGE[status ?? ''] ?? 'off'

export const statusText = (status?: string) => STATUS_TEXT[status ?? ''] ?? (status || '-')

export const fmtTime = (iso?: string) => (iso ? new Date(iso).toLocaleString() : '-')

/** 相对时间：用于「最近上报」等场景，超过 7 天回落为绝对时间 */
export const fmtAgo = (iso?: string) => {
  if (!iso) return '-'
  const diff = Date.now() - new Date(iso).getTime()
  if (!Number.isFinite(diff)) return '-'
  if (diff < 60_000) return '刚刚'
  if (diff < 3_600_000) return `${Math.floor(diff / 60_000)} 分钟前`
  if (diff < 86_400_000) return `${Math.floor(diff / 3_600_000)} 小时前`
  if (diff < 7 * 86_400_000) return `${Math.floor(diff / 86_400_000)} 天前`
  return fmtTime(iso)
}

export const fmtBytes = (bytes?: number) => {
  const n = Number(bytes ?? 0)
  if (!n || n < 0) return '0 B'
  if (n < 1024) return `${n} B`
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`
  if (n < 1024 * 1024 * 1024) return `${(n / 1024 / 1024).toFixed(1)} MB`
  return `${(n / 1024 / 1024 / 1024).toFixed(2)} GB`
}

/** 发布页上传包的大小文案（0 / 缺失显示「未知大小」） */
export const fmtPackageSize = (n: unknown) => {
  const v = Number(n ?? 0)
  return v > 0 ? `${(v / 1024 / 1024).toFixed(2)} MB` : '未知大小'
}

/** 设备显示名：优先使用终端上报的名称，无名称时回落设备 ID */
export const deviceLabel = (device: { deviceId?: string; deviceName?: string }) =>
  device?.deviceName?.trim() || device?.deviceId || '-'
