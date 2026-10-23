/**
 * SQL 方言翻译：sqlite ↔ PostgreSQL / MySQL（纯函数、零依赖，可被 .mjs 测试直接导入）。
 *
 * 覆盖范围 = 本项目实际用到的 sqlite 子集；新增建表语句若用到别的写法，先在这里补规则
 * 并补 test-sql-dialect.mjs 的用例（两个网络驱动的「正确性」几乎全靠这层翻译）。
 */

/** sqlite → PG 方言翻译（纯函数，可单测） */
export function toPgSql(sql: string): string {
    let s = sql
    if (/^PRAGMA journal_mode/i.test(s)) return 'SELECT 1'
    s = s.replace(/INTEGER\s+PRIMARY\s+KEY(\s+AUTOINCREMENT)?/gi, 'BIGSERIAL PRIMARY KEY')
    s = s.replace(/datetime\('now'\)/gi, "to_char(now(), 'YYYY-MM-DD HH:MM:SS')")
    if (/INSERT\s+OR\s+IGNORE\s+INTO/i.test(s)) {
        s = s.replace(/INSERT\s+OR\s+IGNORE\s+INTO/i, 'INSERT INTO')
        if (!/ON CONFLICT/i.test(s)) s = `${s.trimEnd().replace(/;$/, '')} ON CONFLICT DO NOTHING;`
    }
    let n = 0
    s = s.replace(/\?/g, () => `$${++n}`)
    return s
}

/** sqlite → MySQL 方言翻译（纯函数，可单测） */
export function toMySql(sql: string): string {
    let s = sql
    if (/^PRAGMA journal_mode/i.test(s)) return 'SELECT 1'

    // TEXT 做主键/唯一列在 MySQL 必须带长度
    s = s.replace(/TEXT\s+PRIMARY\s+KEY/gi, 'VARCHAR(255) PRIMARY KEY')
    s = s.replace(/TEXT\s+NOT\s+NULL\s+UNIQUE/gi, 'VARCHAR(64) NOT NULL UNIQUE')

    s = s.replace(/INTEGER\s+PRIMARY\s+KEY(\s+AUTOINCREMENT)?/gi, 'BIGINT PRIMARY KEY AUTO_INCREMENT')
    s = s.replace(/datetime\('now'\)/gi, 'NOW()')
    s = s.replace(/CREATE\s+INDEX\s+IF\s+NOT\s+EXISTS/gi, 'CREATE INDEX')

    // INSERT OR IGNORE / ON CONFLICT DO NOTHING → INSERT IGNORE
    if (/INSERT\s+OR\s+IGNORE\s+INTO/i.test(s)) {
        s = s.replace(/INSERT\s+OR\s+IGNORE\s+INTO/i, 'INSERT IGNORE INTO')
    }
    if (/ON\s+CONFLICT[\s\S]*DO\s+NOTHING/i.test(s) && /^\s*INSERT/i.test(s)) {
        s = s.replace(/ON\s+CONFLICT[\s\S]*DO\s+NOTHING/i, '')
        s = s.replace(/^\s*INSERT\s+INTO/i, 'INSERT IGNORE INTO')
    }

    // ON CONFLICT (cols) DO UPDATE SET a = excluded.a → ON DUPLICATE KEY UPDATE a = VALUES(a)
    s = s.replace(/ON\s+CONFLICT\s*(?:\([^)]*\))?\s*DO\s+UPDATE\s+SET/gi, 'ON DUPLICATE KEY UPDATE')
    s = s.replace(/(\w+)\s*=\s*excluded\.(\w+)/gi, (_m, col) => `${col} = VALUES(${col})`)

    // MySQL 保留字：本项目只用小写 key 作列名（SQL 关键字都大写），区分大小写替换
    s = s.replace(/\bkey\b/g, '`key`')

    return s
}
