/**
 * 存储层公共部分：库连接、数据目录、迁移执行、跨域共用的小工具。
 *
 * 拆域说明：原先 1,300+ 行的 store.ts 按领域拆到 store-*.ts，
 * 路由侧仍 `from '.../utils/store'` 导入（store.ts 只做 barrel 转出），故调用方零改动。
 */
import fs from 'node:fs'
import path from 'node:path'
import { DatabaseSync } from 'node:sqlite'
import { applyMigrations } from './migrations'

export const DATA_DIR = path.join(process.cwd(), 'data')
const DB_FILE = path.join(DATA_DIR, 'admin.db')
export const PACKAGE_DIR = path.join(DATA_DIR, 'packages')

export const REPORT_HISTORY_LIMIT = 200
export const UPGRADE_REPORT_LIMIT = 2000

// HMR 重载时复用同一连接
const g = globalThis as any
if (!g.__machineAdminSqlite) {
  fs.mkdirSync(DATA_DIR, { recursive: true })
  const db = new DatabaseSync(DB_FILE)
  db.exec('PRAGMA journal_mode = WAL;')

  // schema 变更统一走版本化迁移（见 migrations.ts）：每条一个事务 + PRAGMA user_version 记录，
  // 失败整体回滚并抛出，不再用 catch 吞掉「加列失败」。
  applyMigrations(db, (msg) => console.log(`[store] ${msg}`))
  g.__machineAdminSqlite = db
}

export const db = g.__machineAdminSqlite as DatabaseSync

export function getPackageDir(): string {
  fs.mkdirSync(PACKAGE_DIR, { recursive: true })
  return PACKAGE_DIR
}
