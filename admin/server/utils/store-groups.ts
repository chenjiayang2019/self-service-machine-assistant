import { db } from './store-db'

/**
 * 设备分组：分组的"身份"存在 `device_groups`（支持空分组、备注、软删），
 * 设备归属**仍以 `devices.group_name` 为唯一事实来源**（不复制、不做外键）。
 *
 * 删除语义（重要）：分组只做**软删**（`deleted_at`），且**组内还有设备时拒绝删除**；
 * 移出设备只清 `devices.group_name`，**绝不删除设备记录**。
 */

export interface DeviceGroupRow {
  name: string
  note: string
  createdAt: string
  deviceCount: number
}

/** 分组列表（不含软删）+ 每组设备数 */
export function listDeviceGroups(): DeviceGroupRow[] {
  const rows = db.prepare(`
    SELECT g.name, g.note, g.created_at,
           (SELECT COUNT(1) FROM devices d WHERE d.group_name = g.name AND d.deleted_at IS NULL) AS device_count
    FROM device_groups g
    WHERE g.deleted_at IS NULL
    ORDER BY g.created_at ASC, g.name ASC
  `).all() as any[]

  return rows.map(r => ({
    name: String(r.name),
    note: r.note ?? '',
    createdAt: r.created_at,
    deviceCount: Number(r.device_count ?? 0)
  }))
}

/** 新建分组；同名若处于软删状态则视为"恢复" */
export function createDeviceGroup(name: string, note = ''): { ok: boolean; error?: string } {
  const n = String(name ?? '').trim()
  if (!n) return { ok: false, error: '分组名不能为空' }
  if (n.length > 40) return { ok: false, error: '分组名过长（最多 40 字）' }

  const exists = db.prepare('SELECT name, deleted_at FROM device_groups WHERE name = ?').get(n) as any
  if (exists && !exists.deleted_at) return { ok: false, error: '分组已存在' }
  if (exists) {
    db.prepare('UPDATE device_groups SET deleted_at = NULL, note = ? WHERE name = ?').run(note, n)
    return { ok: true }
  }

  db.prepare('INSERT INTO device_groups(name, note, created_at) VALUES (?, ?, ?)')
    .run(n, note, new Date().toISOString())
  return { ok: true }
}

/** 改名 / 改备注；改名会同步更新设备归属（逻辑迁移，不复制设备） */
export function updateDeviceGroupInfo(
  oldName: string,
  next: { name?: string; note?: string }
): { ok: boolean; error?: string; renamedDevices?: number } {
  const row = db.prepare('SELECT name FROM device_groups WHERE name = ? AND deleted_at IS NULL').get(oldName) as any
  if (!row) return { ok: false, error: '分组不存在' }

  const newName = next.name == null ? oldName : String(next.name).trim()
  if (!newName) return { ok: false, error: '分组名不能为空' }
  if (newName.length > 40) return { ok: false, error: '分组名过长（最多 40 字）' }

  if (newName !== oldName) {
    const dup = db.prepare('SELECT name FROM device_groups WHERE name = ? AND deleted_at IS NULL').get(newName)
    if (dup) return { ok: false, error: '目标分组名已存在' }

    db.exec('BEGIN')
    try {
      db.prepare('UPDATE device_groups SET name = ?, note = ? WHERE name = ?').run(newName, next.note ?? '', oldName)
      const changes = db.prepare('UPDATE devices SET group_name = ? WHERE group_name = ?').run(newName, oldName).changes
      db.exec('COMMIT')
      return { ok: true, renamedDevices: Number(changes ?? 0) }
    } catch (e) {
      db.exec('ROLLBACK')
      throw e
    }
  }

  db.prepare('UPDATE device_groups SET note = ? WHERE name = ?').run(next.note ?? '', oldName)
  return { ok: true, renamedDevices: 0 }
}

/** 软删分组：组内还有设备时拒绝；只写 deleted_at，不物理删除 */
export function softDeleteDeviceGroup(name: string): { ok: boolean; error?: string } {
  const count = db.prepare('SELECT COUNT(1) AS c FROM devices WHERE group_name = ? AND deleted_at IS NULL').get(name) as any
  const n = Number(count?.c ?? 0)
  if (n > 0) return { ok: false, error: `分组内还有 ${n} 台设备，请先移出后再删除` }

  const info = db.prepare('UPDATE device_groups SET deleted_at = ? WHERE name = ? AND deleted_at IS NULL')
    .run(new Date().toISOString(), name)
  if (Number(info.changes ?? 0) === 0) return { ok: false, error: '分组不存在' }
  return { ok: true }
}
