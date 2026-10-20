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

/**
 * 全部分组 → 活跃设备数（一条聚合 SQL，替代逐组两次查询的 N+1）。
 * 口径与 listGroupDeviceIds 一致：成员表 ∪ 遗留 group_name，排除已逻辑删除设备，按设备去重。
 */
function countDevicesByGroup(): Map<string, number> {
  const rows = db.prepare(`
    SELECT group_name, COUNT(DISTINCT device_id) AS n FROM (
      SELECT m.group_name AS group_name, m.device_id AS device_id
      FROM device_group_members m
      JOIN devices d ON d.device_id = m.device_id AND d.deleted_at IS NULL
      UNION
      SELECT d.group_name AS group_name, d.device_id AS device_id
      FROM devices d
      WHERE d.group_name IS NOT NULL AND d.group_name <> '' AND d.deleted_at IS NULL
    )
    GROUP BY group_name
  `).all() as any[]

  const map = new Map<string, number>()
  for (const r of rows) map.set(String(r.group_name), Number(r.n ?? 0))
  return map
}

/** 分组列表（不含软删）+ 每组设备数 */
export function listDeviceGroups(): DeviceGroupRow[] {
  const rows = db.prepare(`
    SELECT g.name, g.note, g.created_at
    FROM device_groups g
    WHERE g.deleted_at IS NULL
    ORDER BY g.created_at ASC, g.name ASC
  `).all() as any[]

  const counts = countDevicesByGroup()

  return rows.map(r => ({
    name: String(r.name),
    note: r.note ?? '',
    createdAt: r.created_at,
    // 人数来自「成员表 ∪ 遗留 group_name」的并集（多分组），并排除已逻辑删除的设备
    deviceCount: counts.get(String(r.name)) ?? 0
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
      // 受影响设备数（去重）：devices 的主分组与成员表都可能含旧组名，同一台设备只能算一次
      const affected = Number((db.prepare(`
        SELECT COUNT(*) AS n FROM (
          SELECT device_id FROM devices WHERE group_name = ?
          UNION
          SELECT device_id FROM device_group_members WHERE group_name = ?
        )
      `).get(oldName, oldName) as any)?.n ?? 0)

      db.prepare('UPDATE device_groups SET name = ?, note = ? WHERE name = ?').run(newName, next.note ?? '', oldName)
      db.prepare('UPDATE devices SET group_name = ? WHERE group_name = ?').run(newName, oldName)
      // 先删「目标组里已有同设备」的旧成员行：既不触发主键冲突，也不留残留——
      // 旧组改名后就不存在了，残留行会让设备继续显示一个幽灵分组（并集读取会把它捞出来）。
      db.prepare(`
        DELETE FROM device_group_members
        WHERE group_name = ?
          AND device_id IN (SELECT device_id FROM device_group_members WHERE group_name = ?)
      `).run(oldName, newName)
      db.prepare('UPDATE device_group_members SET group_name = ? WHERE group_name = ?').run(newName, oldName)

      db.exec('COMMIT')
      return { ok: true, renamedDevices: affected }
    } catch (e) {
      db.exec('ROLLBACK')
      throw e
    }
  }

  db.prepare('UPDATE device_groups SET note = ? WHERE name = ?').run(next.note ?? '', oldName)
  return { ok: true, renamedDevices: 0 }
}

/** 某设备所属的全部分组（成员表 ∪ 历史遗留的 group_name，两者取并集） */
export function listDeviceGroupsOf(deviceId: string): string[] {
  const rows = db.prepare(`
    SELECT group_name FROM device_group_members WHERE device_id = ?
    UNION
    SELECT group_name FROM devices WHERE device_id = ? AND group_name <> ''
    ORDER BY group_name
  `).all(deviceId, deviceId) as any[]
  return rows.map(r => String(r.group_name))
}

/** 全部分组 → 设备数（排除已逻辑删除设备） */
export function listGroupDeviceIds(groupName: string): string[] {
  const rows = db.prepare(`
    SELECT m.device_id FROM device_group_members m
    JOIN devices d ON d.device_id = m.device_id AND d.deleted_at IS NULL
    WHERE m.group_name = ?
    UNION
    SELECT d.device_id FROM devices d WHERE d.group_name = ? AND d.deleted_at IS NULL
    ORDER BY device_id
  `).all(groupName, groupName) as any[]
  return rows.map(r => String(r.device_id))
}

/**
 * 设置某设备的分组集合（**替换**语义，非增量）。
 * 同步写 devices.group_name = 第一个分组作为"主分组"，保持升级/前端按 groups 作用域的旧逻辑可用；
 * 设备仍在 devices 表里，不会被删除。
 */
export function setDeviceGroups(deviceId: string, groups: string[]): string[] {
  const list = Array.from(new Set(groups.map(g => String(g).trim()).filter(Boolean)))
  const dev = db.prepare('SELECT device_id FROM devices WHERE device_id = ?').get(deviceId)
  if (!dev) return []

  db.exec('BEGIN')
  try {
    db.prepare('DELETE FROM device_group_members WHERE device_id = ?').run(deviceId)
    const ins = db.prepare('INSERT OR IGNORE INTO device_group_members(device_id, group_name, created_at) VALUES (?, ?, ?)')
    const now = new Date().toISOString()
    for (const g of list) ins.run(deviceId, g, now)
    db.prepare('UPDATE devices SET group_name = ? WHERE device_id = ?').run(list[0] ?? '', deviceId)
    db.exec('COMMIT')
  } catch (e) {
    db.exec('ROLLBACK')
    throw e
  }
  return list
}

/** 软删分组：组内还有设备时拒绝；只写 deleted_at，不物理删除 */
export function softDeleteDeviceGroup(name: string): { ok: boolean; error?: string } {
  // 直接数活跃设备（一条 SQL），不再先拉全量 id 再逐台查 deleted_at
  const row = db.prepare(`
    SELECT COUNT(*) AS n FROM devices d
    WHERE d.deleted_at IS NULL
      AND (
        d.device_id IN (SELECT device_id FROM device_group_members WHERE group_name = ?)
        OR d.group_name = ?
      )
  `).get(name, name) as any
  const n = Number(row?.n ?? 0)
  if (n > 0) return { ok: false, error: `分组内还有 ${n} 台设备，请先移出后再删除` }

  const info = db.prepare('UPDATE device_groups SET deleted_at = ? WHERE name = ? AND deleted_at IS NULL')
    .run(new Date().toISOString(), name)
  if (Number(info.changes ?? 0) === 0) return { ok: false, error: '分组不存在' }
  return { ok: true }
}
