/**
 * 终端配置下发：全局默认、按设备覆盖、有效值合并、版本号。
 */
import { db } from './store-db'

// ---------- 终端配置下发（全局默认 + 按设备覆盖） ----------

export type TerminalConfigScope = 'global' | 'device'

function safeParseJson(text: string): any {
  try {
    return JSON.parse(text)
  } catch {
    return null
  }
}

/** 当前配置版本号（任一配置项增/改/删都会自增，终端据此判断是否需要重新拉取） */
export function getConfigVersion(): number {
  const now = new Date().toISOString()
  db.prepare('INSERT INTO config_meta (id, version, updated_at) VALUES (1, 0, ?) ON CONFLICT(id) DO NOTHING').run(now)
  const row = db.prepare('SELECT version FROM config_meta WHERE id = 1').get() as any
  return row?.version ?? 0
}

/** 配置版本号自增并返回新值 */
export function bumpConfigVersion(): number {
  getConfigVersion()
  db.prepare('UPDATE config_meta SET version = version + 1, updated_at = ? WHERE id = 1')
    .run(new Date().toISOString())
  return getConfigVersion()
}

/** 全局默认配置项（key → 值） */
export function listGlobalConfig(): Record<string, any> {
  const rows = db.prepare('SELECT key, value FROM config_settings').all() as any[]
  const result: Record<string, any> = {}
  for (const r of rows) result[r.key] = safeParseJson(r.value)
  return result
}

/** 各设备的覆盖项（deviceId → { key: 值 }） */
export function listDeviceConfigAll(): Record<string, Record<string, any>> {
  const rows = db.prepare('SELECT device_id, key, value FROM device_config_settings').all() as any[]
  const result: Record<string, Record<string, any>> = {}
  for (const r of rows) {
    if (!result[r.device_id]) result[r.device_id] = {}
    result[r.device_id][r.key] = safeParseJson(r.value)
  }
  return result
}

/**
 * 某设备的有效配置（终端拉取用）：设备覆盖 > 全局默认；
 * plugin.* 键拆分为 pluginItems 嵌套结构（{ nginx: { enabled: true } }）。
 */
export function getEffectiveConfigForDevice(deviceId: string) {
  const merged: Record<string, any> = { ...listGlobalConfig() }

  if (deviceId) {
    const rows = db.prepare('SELECT key, value FROM device_config_settings WHERE device_id = ?').all(deviceId) as any[]
    for (const r of rows) merged[r.key] = safeParseJson(r.value)
  }

  const items: Record<string, any> = {}
  const pluginItems: Record<string, Record<string, any>> = {}
  for (const [key, value] of Object.entries(merged)) {
    if (key.startsWith('plugin.')) {
      const parts = key.split('.')
      const pluginId = parts[1]
      const prop = parts.slice(2).join('.')
      if (!pluginId || !prop) continue
      if (!pluginItems[pluginId]) pluginItems[pluginId] = {}
      pluginItems[pluginId][prop] = value
    } else {
      items[key] = value
    }
  }

  return { version: getConfigVersion(), items, pluginItems }
}

/** 写入一条配置项（scope=device 时需传 deviceId），返回新的配置版本号 */
export function setConfig(scope: TerminalConfigScope, deviceId: string, key: string, value: any): number {
  const now = new Date().toISOString()
  if (scope === 'device') {
    db.prepare(`
      INSERT INTO device_config_settings (device_id, key, value, updated_at) VALUES (?, ?, ?, ?)
      ON CONFLICT(device_id, key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at
    `).run(deviceId, key, JSON.stringify(value), now)
  } else {
    db.prepare(`
      INSERT INTO config_settings (key, value, updated_at) VALUES (?, ?, ?)
      ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at
    `).run(key, JSON.stringify(value), now)
  }
  return bumpConfigVersion()
}

/**
 * 批量写入配置项（供「总的下发」使用）：一个事务内完成全部 upsert，最后只自增一次版本号，
 * 避免逐条写入时终端拉取到中间版本。entries 需已通过 configSchema.validateValue 校验。
 */
export function setConfigBatch(scope: TerminalConfigScope, deviceId: string, entries: Record<string, any>): number {
  const keys = Object.keys(entries ?? {})
  if (keys.length === 0) return getConfigVersion()

  const now = new Date().toISOString()
  const globalStmt = db.prepare(`
    INSERT INTO config_settings (key, value, updated_at) VALUES (?, ?, ?)
    ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at
  `)
  const deviceStmt = db.prepare(`
    INSERT INTO device_config_settings (device_id, key, value, updated_at) VALUES (?, ?, ?, ?)
    ON CONFLICT(device_id, key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at
  `)

  db.exec('BEGIN')
  try {
    for (const key of keys) {
      const value = JSON.stringify(entries[key])
      if (scope === 'device') deviceStmt.run(deviceId, key, value, now)
      else globalStmt.run(key, value, now)
    }
    db.exec('COMMIT')
  } catch (err) {
    try { db.exec('ROLLBACK') } catch { /* 回滚失败不掩盖原始错误 */ }
    throw err
  }
  return bumpConfigVersion()
}

/** 删除一条配置项（删除后终端回落为本地配置或更外层的值），返回新的配置版本号 */
export function deleteConfig(scope: TerminalConfigScope, deviceId: string, key: string): number {
  if (scope === 'device') {
    db.prepare('DELETE FROM device_config_settings WHERE device_id = ? AND key = ?').run(deviceId, key)
  } else {
    db.prepare('DELETE FROM config_settings WHERE key = ?').run(key)
  }
  return bumpConfigVersion()
}
