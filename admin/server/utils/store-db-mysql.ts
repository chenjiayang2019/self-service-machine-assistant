/**
 * 实验性 MySQL 驱动（基于同步桥 store-db-bridge.ts）。
 *
 * 方言翻译（sqlite → MySQL 8，覆盖本项目用到的子集）：
 *   - `?` 占位符 MySQL 原生支持（不翻译）
 *   - `INTEGER PRIMARY KEY [AUTOINCREMENT]` → BIGINT PRIMARY KEY AUTO_INCREMENT
 *   - `TEXT PRIMARY KEY` / `TEXT NOT NULL UNIQUE` → VARCHAR(255)/VARCHAR(64)（MySQL 的 TEXT 做主键/唯一列必须给前缀长度）
 *   - `INSERT OR IGNORE INTO` → INSERT IGNORE INTO
 *   - `… ON CONFLICT (cols) DO NOTHING` → 去掉尾子句 + INSERT IGNORE
 *   - `… ON CONFLICT (cols) DO UPDATE SET a = excluded.a …` → ON DUPLICATE KEY UPDATE a = VALUES(a) …
 *   - `datetime('now')` → NOW()
 *   - `CREATE INDEX IF NOT EXISTS` → 去掉 IF NOT EXISTS（迁移只跑一次，靠 _schema_version 保证）
 *   - 列名 `key`（MySQL 保留字）→ 反引号；仅小写 `key` 作为标识符时替换
 *   - PRAGMA user_version / table_info → _schema_version / information_schema
 *
 * 启用：NUXT_DB_DRIVER=mysql + NUXT_DB_MYSQL=<连接串> + pnpm -C admin add mysql2
 * ⚠️ 实验性：启用前先用真实业务流量验证。
 */
import type { SqlDb, SqlStatement } from './store-db'
import { createSyncBridge, WORKER_POST_SNIPPET, type SyncBridge } from './store-db-bridge'
import { toMySql } from './sql-dialect'

const MYSQL_WORKER = `
const { parentPort, workerData } = require('node:worker_threads')
const { createRequire } = require('node:module')
const req = createRequire(workerData.resolveModuleFrom)
const mysql = req('mysql2/promise')

let pool = null
let ready = null
function ensure() {
  if (!ready) {
    const u = new URL(workerData.connectionString)
    pool = mysql.createPool({
      host: u.hostname,
      port: Number(u.port || 3306),
      user: decodeURIComponent(u.username),
      password: decodeURIComponent(u.password),
      database: u.pathname.replace(/^\\//, ''),
      connectionLimit: 1,
      multipleStatements: true
    })
    ready = pool.query('CREATE TABLE IF NOT EXISTS _schema_version (id INT PRIMARY KEY, version INT NOT NULL)')
  }
  return ready
}

${WORKER_POST_SNIPPET}

parentPort.on('message', async (msg) => {
  const { id, kind, sql, params } = msg
  try {
    await ensure()
    if (kind === 'exec') {
      if (/^PRAGMA user_version = /i.test(sql)) {
        const v = Number(sql.split('=')[1].trim())
        await pool.query('INSERT INTO _schema_version (id, version) VALUES (1, ?) ON DUPLICATE KEY UPDATE version = VALUES(version)', [v])
      } else {
        await pool.query(sql)
      }
      post(id, { ok: true, changes: 0 })
    } else if (kind === 'run') {
      const [r] = await pool.query(sql, params || [])
      post(id, { ok: true, changes: (r && r.affectedRows) || 0 })
    } else {
      const [rows] = await pool.query(sql, params || [])
      post(id, kind === 'all'
        ? { ok: true, rows }
        : { ok: true, row: rows[0] === undefined ? null : rows[0] })
    }
  } catch (e) {
    post(id, { ok: false, err: String((e && e.message) || e) })
  }
})
`


export function createMySqlDriver(opts: {
    connectionString: string
    resolveModuleFrom: string
    log?: (msg: string) => void
}): SqlDb {
    if (!opts.connectionString) {
        throw new Error('NUXT_DB_DRIVER=mysql 需要 NUXT_DB_MYSQL 连接串（如 mysql://user:pass@host:3306/db）')
    }
    const bridge: SyncBridge = createSyncBridge({
        workerSource: MYSQL_WORKER,
        workerData: { connectionString: opts.connectionString, resolveModuleFrom: opts.resolveModuleFrom },
        workerName: 'mysql-worker',
        log: opts.log
    })

    function prepare(sql: string): SqlStatement {
        const trimmed = sql.trim()
        if (/^PRAGMA user_version/i.test(trimmed)) {
            const q = 'SELECT version AS user_version FROM _schema_version WHERE id = 1'
            return {
                run: () => ({ changes: 0 }),
                get: () => bridge.query('get', q, []),
                all: () => bridge.query('all', q, [])
            }
        }
        const tableInfo = /^PRAGMA table_info\(([^)]+)\)/i.exec(trimmed)
        if (tableInfo) {
            const table = tableInfo[1].replace(/['"]/g, '').trim()
            const q = 'SELECT column_name AS name FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = ? ORDER BY ordinal_position'
            return {
                run: () => ({ changes: 0 }),
                get: () => bridge.query('get', q, [table]),
                all: () => bridge.query('all', q, [table])
            }
        }
        return {
            run: (...p: any[]) => bridge.query('run', toMySql(sql), p),
            get: (...p: any[]) => bridge.query('get', toMySql(sql), p),
            all: (...p: any[]) => bridge.query('all', toMySql(sql), p)
        }
    }

    return {
        prepare,
        exec(sql: string) {
            bridge.query('exec', toMySql(sql), [])
        }
    }
}
