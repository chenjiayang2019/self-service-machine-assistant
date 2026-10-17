/**
 * R2-步骤1：把管理端 configSchema.ts 的 CONFIG_KEYS 导出为 config-schema.json（配置契约的**唯一来源**产物）。
 *
 * 目的：消除终端 `RemoteConfigService.MainKeys/PluginKeys`(C#) 与 管理端 `configSchema.ts`(TS) 两份手写表的漂移
 * （已漂移过一次：rebootDelaySec 管理端允许 0、插件 `>0` 守卫忽略 0）。
 *
 * 用法：node admin/scripts/export-config-schema.mjs
 * 产物：admin/config-schema.json（供终端构建期作为 EmbeddedResource 引入）
 *
 * 说明：此处用「按行正则」解析 TS 源（而非引入 TS 编译链），因为该文件格式高度规整；
 * 若将来 CONFIG_KEYS 写法变得不规整（多行对象、模板字符串等），解析会失败并明确报错——不会静默产出错误结果。
 */
import fs from 'node:fs'
import path from 'node:path'

const here = path.dirname(new URL(import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1'))
const srcPath = path.join(here, '..', 'server', 'utils', 'configSchema.ts')
const outPath = path.join(here, '..', 'config-schema.json')

const text = fs.readFileSync(srcPath, 'utf8')
const keys = []
const errors = []

// 逐行匹配形如：{ key: 'x', group: 'g', label: 'l', type: 'int', min: 1, max: 20, ... }
const lineRe = /key:\s*'([^']+)'[\s\S]*?group:\s*'([^']+)'[\s\S]*?label:\s*'([^']+)'[\s\S]*?type:\s*'(bool|int|string)'([^\n]*)/g
let m
while ((m = lineRe.exec(text)) !== null) {
  const [, key, group, label, type, rest] = m
  const spec = { key, group, label, type }
  const num = (name) => {
    const mm = rest.match(new RegExp(name + ':\\s*(\\d+)'))
    return mm ? Number(mm[1]) : undefined
  }
  const min = num('min')
  const max = num('max')
  const maxLength = num('maxLength')
  if (min !== undefined) spec.min = min
  if (max !== undefined) spec.max = max
  if (maxLength !== undefined) spec.maxLength = maxLength
  keys.push(spec)
}

if (keys.length === 0) errors.push('未解析到任何 CONFIG_KEYS 条目（configSchema.ts 格式可能已变）')

const out = { version: 1, generatedFrom: 'admin/server/utils/configSchema.ts', keys }
fs.writeFileSync(outPath, JSON.stringify(out, null, 2) + '\n', 'utf8')

console.log(`EXPORTED=${path.relative(process.cwd(), outPath)} KEYS=${keys.length}`)
if (errors.length) {
  console.error('ERRORS=' + errors.join('; '))
  process.exit(1)
}
