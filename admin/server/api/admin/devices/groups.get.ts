import { db } from '../../../utils/store-db'

// 分组名全集：多对多成员表 ∪ 设备上的遗留 group_name（老终端仍在写）
export default defineEventHandler(() => {
  const rows = db.prepare(`
    SELECT group_name AS name FROM device_group_members
    UNION
    SELECT group_name FROM devices WHERE group_name <> ''
    ORDER BY name
  `).all() as any[]
  return { code: 0, data: rows.map(r => String(r.name)) }
})
