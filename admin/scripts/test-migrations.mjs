/**
 * 数据库迁移的回归脚本（无需额外依赖，直接用 Node 内置 sqlite + 类型剥离跑 TS）。
 *
 * 用法：
 *   node --experimental-strip-types --experimental-sqlite admin/scripts/test-migrations.mjs
 *
 * 为什么值得单独测：迁移出错的表现是「库起不来」或「老库升级后少了一列」，
 * 而控制中心是运维唯一入口 —— 这种故障没有降级路径。四种形态都必须成立：
 *   1) 全新库        → 建表 + 版本推进
 *   2) 老库缺列      → 补列成功
 *   3) 老库已有列    → 不报 duplicate column（历史上用 ad-hoc ALTER 加过）
 *   4) 重复启动      → 幂等，不重复执行
 * 以及：迁移不得丢数据。
 */
import { DatabaseSync } from 'node:sqlite'
import { pathToFileURL } from 'node:url'
import { fileURLToPath } from 'node:url'
import path from 'node:path'
import os from 'node:os'
import fs from 'node:fs'

const here = path.dirname(fileURLToPath(import.meta.url))
const migrationsPath = path.join(here, '..', 'server', 'utils', 'migrations.ts')
const { MIGRATIONS, applyMigrations, hasColumn } = await import(pathToFileURL(migrationsPath).href)

const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'mig-test-'))
const newDb = () => new DatabaseSync(path.join(tmpDir, `${Math.random().toString(36).slice(2)}.db`))
const version = (db) => Number(db.prepare('PRAGMA user_version').get().user_version)
// 版本号不写死：新增迁移时测试无需改动
const LATEST = MIGRATIONS[MIGRATIONS.length - 1].version

let pass = 0
let fail = 0
const check = (name, ok, extra = '') => {
  if (ok) {
    pass++
    console.log(`  [OK]   ${name}`)
  } else {
    fail++
    console.log(`  [FAIL] ${name}${extra ? ' → ' + extra : ''}`)
  }
}

// 1) 全新库
{
  const db = newDb()
  const r = applyMigrations(db, () => {})
  check('全新库：迁移到最新版本', r.to === LATEST, JSON.stringify(r))
  check('全新库：devices 表已建', db.prepare("SELECT name FROM sqlite_master WHERE name='devices'").all().length === 1)
  check('全新库：nginx_tasks.action 列存在', hasColumn(db, 'nginx_tasks', 'action'))
  check('全新库：admin_roles 表已建（角色可自定义）', db.prepare("SELECT name FROM sqlite_master WHERE name='admin_roles'").all().length === 1)
  check(`全新库：user_version = ${LATEST}`, version(db) === LATEST)
  check('全新库：v2 因列已存在被跳过（不报 duplicate）', r.skipped.includes('nginx-tasks-action-column'), JSON.stringify(r.skipped))
  db.close()
}

// 2) 更老的库：表已建但没有 action 列
{
  const db = newDb()
  db.exec('BEGIN'); db.exec(MIGRATIONS[0].sql); db.exec('COMMIT')
  db.exec('ALTER TABLE nginx_tasks DROP COLUMN action')
  check('老库(缺列)：前置结构确实没有 action', !hasColumn(db, 'nginx_tasks', 'action'))
  const r = applyMigrations(db, () => {})
  check('老库(缺列)：v2 被真正执行', r.applied.includes('nginx-tasks-action-column'), JSON.stringify(r.applied))
  check('老库(缺列)：列已补上', hasColumn(db, 'nginx_tasks', 'action'))
  check(`老库(缺列)：user_version = ${LATEST}`, version(db) === LATEST)
  db.close()
}

// 3) 老库：老代码已用 ad-hoc ALTER 加过该列
{
  const db = newDb()
  db.exec('BEGIN'); db.exec(MIGRATIONS[0].sql); db.exec('COMMIT')
  const r = applyMigrations(db, () => {})
  check('老库(已有列)：不重复加列、不抛错', r.skipped.includes('nginx-tasks-action-column'), JSON.stringify(r))
  check(`老库(已有列)：user_version = ${LATEST}`, version(db) === LATEST)
  db.close()
}

// 4) 重复启动幂等
{
  const db = newDb()
  applyMigrations(db, () => {})
  const r2 = applyMigrations(db, () => {})
  check('重复启动：无迁移被执行', r2.applied.length === 0 && r2.skipped.length === 0, JSON.stringify(r2))
  check(`重复启动：from 已是 ${LATEST}`, r2.from === LATEST)
  db.close()
}

// 5) 迁移不丢数据
{
  const db = newDb()
  db.exec('BEGIN'); db.exec(MIGRATIONS[0].sql); db.exec('COMMIT')
  db.exec("INSERT INTO devices (device_id, first_seen, last_seen) VALUES ('SM-TEST','2026-01-01','2026-01-02')")
  applyMigrations(db, () => {})
  const row = db.prepare("SELECT device_id FROM devices WHERE device_id='SM-TEST'").get()
  check('迁移后既有数据保留', !!row && row.device_id === 'SM-TEST')
  db.close()
}

try { fs.rmSync(tmpDir, { recursive: true, force: true }) } catch { /* 清理失败不影响结论 */ }

console.log(`\n结果: ${pass} 通过, ${fail} 失败`)
process.exit(fail === 0 ? 0 : 1)
