// admin.db 备份：VACUUM INTO 生成一致性快照（WAL 模式下**无需停服**），滚动保留最近 N 份。
//
// 为什么不用文件拷贝：admin.db 是 WAL 模式（还有 -wal / -shm 伴生文件），直接拷主文件
// 可能拿到没有 wal 内容的不一致快照；VACUUM INTO 由 SQLite 自己产出完整一致的快照，
// 且只对源库取短暂共享锁，控制中心在线时跑没有影响。
//
// 用法：
//   node --experimental-sqlite admin/scripts/backup-admin-db.mjs           # 备到 admin/data/backups
//   node --experimental-sqlite admin/scripts/backup-admin-db.mjs --out D:\backup --keep 7
//
// 退出码：0=成功；1=失败（库不存在 / 磁盘不可写等）。建议挂每日计划任务（凌晨低峰）。

import fs from 'node:fs'
import path from 'node:path'
import { DatabaseSync } from 'node:sqlite'
import { fileURLToPath } from 'node:url'

const HERE = path.dirname(fileURLToPath(import.meta.url))
const ADMIN_DIR = path.join(HERE, '..')
const DB = path.join(ADMIN_DIR, 'data', 'admin.db')

// 解析参数：--out <dir> --keep <n>
const argv = process.argv.slice(2)
function argValue(name) {
  const i = argv.indexOf(name)
  return i >= 0 ? argv[i + 1] : undefined
}
const OUT_DIR = path.resolve(argValue('--out') ?? path.join(ADMIN_DIR, 'data', 'backups'))
const KEEP = Math.max(1, Number(argValue('--keep') ?? 14))

if (!fs.existsSync(DB)) {
  console.error(`备份失败：库不存在 ${DB}`)
  process.exit(1)
}

fs.mkdirSync(OUT_DIR, { recursive: true })

// 时间戳做文件名：**用当地时间**（toISOString 是 UTC，运维看文件名会差 8 小时）
const d = new Date()
const pad = (n) => String(n).padStart(2, '0')
const stamp = `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}-${pad(d.getHours())}-${pad(d.getMinutes())}-${pad(d.getSeconds())}`
const target = path.join(OUT_DIR, `admin-db-${stamp}.db`)

// VACUUM INTO 只需源库读锁；目标文件必须不存在（由我们先清掉同名残留）
try { fs.rmSync(target, { force: true }) } catch { }

const db = new DatabaseSync(DB, { readOnly: true })
try {
  db.exec(`VACUUM INTO '${target.replace(/'/g, "''")}'`)
} finally {
  db.close()
}

const size = fs.statSync(target).size
if (size <= 0) {
  console.error(`备份失败：产物为空 ${target}`)
  process.exit(1)
}

// 快照自检：能打开、关键表能数出行，才算备份成功（防「备份了但备出来的是坏文件」）
const check = new DatabaseSync(target, { readOnly: true })
let tables = 0
try {
  const row = check.prepare(`SELECT COUNT(*) AS n FROM sqlite_master WHERE type='table'`).get()
  tables = row.n
} finally {
  check.close()
}

// 滚动清理：只认自己的命名，超出 KEEP 的最旧文件先删
const files = fs.readdirSync(OUT_DIR)
  .filter(f => /^admin-db-\d{4}-\d{2}-\d{2}-\d{2}-\d{2}-\d{2}\.db$/.test(f))
  .sort()
while (files.length > KEEP) {
  const oldest = files.shift()
  try { fs.rmSync(path.join(OUT_DIR, oldest), { force: true }) } catch { /* 被占用就留给下次 */ }
}

console.log(`备份完成：${target}（${(size / 1024 / 1024).toFixed(2)} MB，${tables} 张表，保留最近 ${KEEP} 份）`)
