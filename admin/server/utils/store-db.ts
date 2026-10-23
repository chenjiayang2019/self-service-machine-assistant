/**
 * 存储层公共部分：数据库驱动选择、迁移执行、跨域共用的小工具。
 *
 * 拆域说明：原先 1,300+ 行的 store.ts 按领域拆到 store-*.ts，
 * 路由侧仍 `from '.../utils/store'` 导入（store.ts 只做 barrel 转出），故调用方零改动。
 *
 * ── 数据库驱动（多数据库支持）──────────────────────────────────────────
 * 全项目 100+ 处 `db.prepare(...).run/get/all` 是**同步**调用面（node:sqlite 的形状），
 * 因此驱动层统一提供同签名的同步接口；切换引擎不改任何业务代码。
 *
 *   NUXT_DB_DRIVER=sqlite   （默认）node:sqlite；库文件 NUXT_DB_PATH（默认 data/admin.db）
 *   NUXT_DB_DRIVER=postgres 实验性：worker_threads + Atomics 同步桥接 pg 连接池
 *                           （连接串 NUXT_DB_PG；需 pnpm -C admin add pg）
 *   NUXT_DB_DRIVER=mysql    实验性：同上桥接 mysql2 连接池
 *                           （连接串 NUXT_DB_MYSQL；需 pnpm -C admin add mysql2）
 *                           任何网络库都是异步的，同步桥是让既有同步调用面零改动的唯一途径，
 *                           属实验性实现，启用前请先用真实业务流量验证（见 store-db-*.ts）。
 */
import fs from 'node:fs'
import path from 'node:path'
import { DatabaseSync } from 'node:sqlite'
import { applyMigrations } from './migrations'
import { createPgDriver } from './store-db-pg'
import { createMySqlDriver } from './store-db-mysql'

export const DATA_DIR = path.join(process.cwd(), 'data')
export const PACKAGE_DIR = path.join(DATA_DIR, 'packages')

export const REPORT_HISTORY_LIMIT = 200
export const UPGRADE_REPORT_LIMIT = 2000

/** 驱动无关的最小同步接口（node:sqlite DatabaseSync 的结构子集） */
export interface SqlStatement {
    run(...params: any[]): { changes: number | bigint }
    get(...params: any[]): any
    all(...params: any[]): any[]
}
export interface SqlDb {
    prepare(sql: string): SqlStatement
    exec(sql: string): void
}

export const DB_DRIVER = (process.env.NUXT_DB_DRIVER ?? 'sqlite').toLowerCase()
export const DB_FILE = process.env.NUXT_DB_PATH
    ? path.resolve(process.env.NUXT_DB_PATH)
    : path.join(DATA_DIR, 'admin.db')

// HMR 重载时复用同一连接
const g = globalThis as any
if (!g.__machineAdminDb) {
    let db: SqlDb

    const moduleBase = path.join(process.cwd(), 'package.json')
    if (DB_DRIVER === 'postgres') {
        // 实验性 PG 驱动（worker 同步桥）。连接串 NUXT_DB_PG；pg 包在 admin/node_modules
        db = createPgDriver({
            connectionString: process.env.NUXT_DB_PG ?? '',
            resolveModuleFrom: moduleBase,
            log: (msg) => console.log(`[store:pg] ${msg}`)
        })
    } else if (DB_DRIVER === 'mysql') {
        // 实验性 MySQL 驱动（同一同步桥）。连接串 NUXT_DB_MYSQL；mysql2 包在 admin/node_modules
        db = createMySqlDriver({
            connectionString: process.env.NUXT_DB_MYSQL ?? '',
            resolveModuleFrom: moduleBase,
            log: (msg) => console.log(`[store:mysql] ${msg}`)
        })
    } else {
        if (DB_DRIVER !== 'sqlite') {
            console.warn(`[store] 未知 NUXT_DB_DRIVER=${DB_DRIVER}，回退 sqlite`)
        }
        fs.mkdirSync(path.dirname(DB_FILE), { recursive: true })
        const sqlite = new DatabaseSync(DB_FILE)
        sqlite.exec('PRAGMA journal_mode = WAL;')
        db = sqlite as unknown as SqlDb
    }

    // schema 变更统一走版本化迁移（见 migrations.ts）：每条一个事务 + 版本号记录，
    // 失败整体回滚并抛出，不再用 catch 吞掉「加列失败」。
    applyMigrations(db as any, (msg) => console.log(`[store] ${msg}`))
    g.__machineAdminDb = db
}

export const db = g.__machineAdminDb as unknown as SqlDb

export function getPackageDir(): string {
    fs.mkdirSync(PACKAGE_DIR, { recursive: true })
    return PACKAGE_DIR
}
