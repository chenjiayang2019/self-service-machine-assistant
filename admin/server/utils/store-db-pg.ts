/**
 * 实验性 PostgreSQL 驱动（基于同步桥 store-db-bridge.ts）。
 *
 * 方言翻译（sqlite → PG，覆盖本项目用到的子集）：
 *   - `?` 占位符 → $1..$n（假定 SQL 字面量里不含 ?，本项目满足）
 *   - `INTEGER PRIMARY KEY [AUTOINCREMENT]` → BIGSERIAL PRIMARY KEY
 *   - `INSERT OR IGNORE INTO` → INSERT INTO … ON CONFLICT DO NOTHING
 *   - `datetime('now')` → to_char(now(), 'YYYY-MM-DD HH:MM:SS')
 *   - PRAGMA user_version / table_info / journal_mode → 驱动内翻译（_schema_version / information_schema）
 *
 * 启用：NUXT_DB_DRIVER=postgres + NUXT_DB_PG=<连接串> + pnpm -C admin add pg
 * ⚠️ 实验性：启用前先用真实业务流量验证。
 */
import type { SqlDb, SqlStatement } from './store-db'
import { createSyncBridge, WORKER_POST_SNIPPET, type SyncBridge } from './store-db-bridge'
import { toPgSql } from './sql-dialect'

const PG_WORKER = `
const { parentPort, workerData } = require('node:worker_threads')
const { createRequire } = require('node:module')
const req = createRequire(workerData.resolveModuleFrom)
const { Pool } = req('pg')
const pool = new Pool({ connectionString: workerData.connectionString, max: 1 })
const ready = pool.query('CREATE TABLE IF NOT EXISTS _schema_version (id INTEGER PRIMARY KEY, version INTEGER NOT NULL)')

${WORKER_POST_SNIPPET}

parentPort.on('message', async (msg) => {
  const { id, kind, sql, params } = msg
  try {
    await ready
    if (kind === 'exec') {
      if (/^PRAGMA user_version = /i.test(sql)) {
        const v = Number(sql.split('=')[1].trim())
        await pool.query(
          'INSERT INTO _schema_version (id, version) VALUES (1, $1) ON CONFLICT (id) DO UPDATE SET version = $1', [v]
        )
      } else {
        await pool.query(sql)
      }
      post(id, { ok: true, changes: 0 })
    } else {
      const res = await pool.query(sql, params || [])
      if (kind === 'all') post(id, { ok: true, rows: res.rows })
      else post(id, { ok: true, row: res.rows[0] === undefined ? null : res.rows[0], changes: res.rowCount })
    }
  } catch (e) {
    post(id, { ok: false, err: String((e && e.message) || e) })
  }
})
`


export function createPgDriver(opts: {
    connectionString: string
    resolveModuleFrom: string
    log?: (msg: string) => void
}): SqlDb {
    if (!opts.connectionString) {
        throw new Error('NUXT_DB_DRIVER=postgres 需要 NUXT_DB_PG 连接串（如 postgres://user:pass@host:5432/db）')
    }
    const bridge: SyncBridge = createSyncBridge({
        workerSource: PG_WORKER,
        workerData: { connectionString: opts.connectionString, resolveModuleFrom: opts.resolveModuleFrom },
        workerName: 'pg-worker',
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
            const q = 'SELECT column_name AS name FROM information_schema.columns WHERE table_name = $1 ORDER BY ordinal_position'
            return {
                run: () => ({ changes: 0 }),
                get: () => bridge.query('get', q, [table]),
                all: () => bridge.query('all', q, [table])
            }
        }
        return {
            run: (...p: any[]) => bridge.query('run', toPgSql(sql), p),
            get: (...p: any[]) => bridge.query('get', toPgSql(sql), p),
            all: (...p: any[]) => bridge.query('all', toPgSql(sql), p)
        }
    }

    return {
        prepare,
        exec(sql: string) {
            bridge.query('exec', toPgSql(sql), [])
        }
    }
}
