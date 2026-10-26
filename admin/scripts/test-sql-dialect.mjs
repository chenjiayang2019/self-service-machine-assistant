// SQL 方言翻译 + 同步桥协议的回归测试（零依赖，不需要真实数据库）。
//
// 为什么需要：PG / MySQL 驱动在本机没有实例可联调，但有两块是可以**纯逻辑验证**的：
//   1) 方言翻译（sqlite → PG / MySQL）—— 写错一个正则就是运行期报表不存在或语法错误；
//   2) 同步桥协议（Atomics/SAB）—— 写错就是整站卡死，且没有任何日志。
// 这里用合成 SQL 与一个 echo worker 把这两块钉住；真实数据库联调仍需要有人提供实例。
//
// 用法：node --experimental-strip-types admin/scripts/test-sql-dialect.mjs
// 退出码：0=全部通过；1=有失败。

import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import { toPgSql, toMySql } from '../server/utils/sql-dialect.ts'
import { createSyncBridge, WORKER_POST_SNIPPET } from '../server/utils/store-db-bridge.ts'

let pass = 0
let fail = 0

function check(name, actual, expected) {
  if (actual === expected) {
    pass++
    console.log(`ok   ${name}`)
  } else {
    fail++
    console.log(`FAIL ${name}\n     期望: ${JSON.stringify(expected)}\n     实际: ${JSON.stringify(actual)}`)
  }
}

function checkMatch(name, actual, re) {
  if (re.test(actual)) {
    pass++
    console.log(`ok   ${name}`)
  } else {
    fail++
    console.log(`FAIL ${name}\n     正则: ${re}\n     实际: ${JSON.stringify(actual)}`)
  }
}

// ---------- PG 方言 ----------
check('PG 占位符转 $n', toPgSql('SELECT * FROM t WHERE a = ? AND b = ?'), 'SELECT * FROM t WHERE a = $1 AND b = $2')
check('PG 自增主键', toPgSql('CREATE TABLE x (id INTEGER PRIMARY KEY AUTOINCREMENT)'), 'CREATE TABLE x (id BIGSERIAL PRIMARY KEY)')
check(
  'PG INSERT OR IGNORE → ON CONFLICT DO NOTHING',
  toPgSql('INSERT OR IGNORE INTO a (b, c) VALUES (?, ?)'),
  'INSERT INTO a (b, c) VALUES ($1, $2) ON CONFLICT DO NOTHING;'
)
check('PG datetime(now)', toPgSql("SELECT datetime('now')"), "SELECT to_char(now(), 'YYYY-MM-DD HH:MM:SS')")
check('PG journal_mode 跳过', toPgSql('PRAGMA journal_mode = WAL;'), 'SELECT 1')

// ---------- MySQL 方言 ----------
check(
  'MySQL 自增主键',
  toMySql('CREATE TABLE x (id INTEGER PRIMARY KEY AUTOINCREMENT)'),
  'CREATE TABLE x (id BIGINT PRIMARY KEY AUTO_INCREMENT)'
)
check(
  'MySQL TEXT 主键 → VARCHAR',
  toMySql('CREATE TABLE x (device_id TEXT PRIMARY KEY)'),
  'CREATE TABLE x (device_id VARCHAR(255) PRIMARY KEY)'
)
check(
  'MySQL TEXT 唯一列 → VARCHAR',
  toMySql('CREATE TABLE x (username TEXT NOT NULL UNIQUE)'),
  'CREATE TABLE x (username VARCHAR(64) NOT NULL UNIQUE)'
)
check(
  'MySQL INSERT OR IGNORE → INSERT IGNORE',
  toMySql('INSERT OR IGNORE INTO a (b) VALUES (?)'),
  'INSERT IGNORE INTO a (b) VALUES (?)'
)
check(
  'MySQL ON CONFLICT DO NOTHING（INSERT）→ INSERT IGNORE',
  toMySql('INSERT INTO config_meta (id, version) VALUES (1, 0) ON CONFLICT(id) DO NOTHING'),
  'INSERT IGNORE INTO config_meta (id, version) VALUES (1, 0) '
)
check(
  'MySQL ON CONFLICT DO UPDATE → ON DUPLICATE KEY UPDATE',
  toMySql('INSERT INTO t (a, b) VALUES (?, ?) ON CONFLICT(a) DO UPDATE SET b = excluded.b'),
  'INSERT INTO t (a, b) VALUES (?, ?) ON DUPLICATE KEY UPDATE b = VALUES(b)'
)
check(
  'MySQL CREATE INDEX 去掉 IF NOT EXISTS',
  toMySql('CREATE INDEX IF NOT EXISTS idx_a ON t(a)'),
  'CREATE INDEX idx_a ON t(a)'
)
check('MySQL datetime(now) → NOW()', toMySql("SELECT datetime('now')"), 'SELECT NOW()')
check('MySQL key 列加反引号', toMySql('SELECT key, value FROM t'), 'SELECT `key`, value FROM t')
// 角色表的主键叫 role_key：不能因为 MySQL 的关键字替换规则把后缀 key 也加反引号（会变成 role_`key`）
check('MySQL role_key 不被当成保留字', toMySql('CREATE TABLE admin_roles (role_key TEXT PRIMARY KEY)'), 'CREATE TABLE admin_roles (role_key VARCHAR(255) PRIMARY KEY)')
checkMatch('MySQL 不误伤 ON DUPLICATE KEY 关键字', toMySql('INSERT INTO t (a) VALUES (?) ON CONFLICT(a) DO UPDATE SET key = excluded.key'), /ON DUPLICATE KEY UPDATE `key` = VALUES\(`key`\)/)

// ---------- 同步桥协议（echo worker，不需要数据库） ----------
const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'bridge-test-'))
const ECHO_WORKER = `
const { parentPort, workerData } = require('node:worker_threads')
${WORKER_POST_SNIPPET}
parentPort.on('message', (msg) => {
  if (msg.sql === 'boom') { post(msg.id, { ok: false, err: 'synthetic failure' }); return }
  post(msg.id, { ok: true, rows: [{ echo: msg.sql, params: msg.params, kind: msg.kind }], changes: 3 })
})
`
const bridge = createSyncBridge({
  workerSource: ECHO_WORKER,
  workerData: {},
  workerName: 'echo-worker',
  cacheDir: tmp
})

try {
  const rows = bridge.query('all', 'SELECT 1', [42])
  check('桥接 all：拿到结果', JSON.stringify(rows), JSON.stringify([{ echo: 'SELECT 1', params: [42], kind: 'all' }]))
  const run = bridge.query('run', 'UPDATE t SET a = 1', [])
  check('桥接 run：changes 透传', String(run.changes), '3')
  const exec = bridge.query('exec', 'BEGIN', [])
  check('桥接 exec：返回 changes', String(exec.changes), '3')

  let errMsg = ''
  try { bridge.query('all', 'boom', []) } catch (e) { errMsg = String(e.message) }
  checkMatch('桥接 错误透传', errMsg, /synthetic failure/)
} finally {
  bridge.close()
  try { fs.rmSync(tmp, { recursive: true, force: true }) } catch { /* 忽略 */ }
}

console.log('')
if (fail) {
  console.log(`结果: ${pass} 通过, ${fail} 失败`)
  process.exit(1)
}
console.log(`结果: ${pass} 通过, 0 失败`)
