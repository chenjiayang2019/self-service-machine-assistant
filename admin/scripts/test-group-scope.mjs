/**
 * 「按分组下发」口径的回归脚本（零依赖：Node 内置 sqlite + 类型剥离）。
 *
 * 用法：
 *   node --experimental-strip-types --experimental-sqlite admin/scripts/test-group-scope.mjs
 *
 * 为什么必须单独测：
 * 设备归属有**两处**存储 —— 多对多成员表 `device_group_members` 与兼容用的主分组 `devices.group_name`。
 * 读的地方一律取并集，写的地方必须两处同改。历史上这里出过两次「静默漏设备」：
 *   1) 任务按 groups 匹配时只比 `devices.group_name` ⇒ 设备属于 A、B 但主分组是 A，
 *      发给 B 的升级/前端/系统任务**永远不会被它拉到**（看板还显示目标 0 台，看不出错）；
 *   2) 设备详情页 / 批量改分组只写 `group_name` ⇒ 旧成员行残留，设备同时留在新旧两个组，
 *      旧组删不掉、按旧组下发仍会命中。
 *
 * 两个问题都不会报错，只能靠断言。测试用临时目录启一个全新库（process.chdir 必须在 import 之前，
 * 因为 store-db 在模块加载时就把 DATA_DIR 定死了）。
 */
import { pathToFileURL } from 'node:url'
import { fileURLToPath } from 'node:url'
import { register } from 'node:module'
import path from 'node:path'
import os from 'node:os'
import fs from 'node:fs'

// store-*.ts 之间用无扩展名的相对导入（Nuxt 打包器能解析，Node 的 ESM 不行）。
// 这里注册一个极小的解析钩子，把 './xxx' 补成 './xxx.ts'，才能在裸 Node 下直接跑源码。
register('data:text/javascript,' + encodeURIComponent(`
export async function resolve(specifier, context, next) {
  if (specifier.startsWith('.') && !/\\.[cm]?[jt]s$/i.test(specifier)) {
    try { return await next(specifier + '.ts', context) } catch { /* 落回原样 */ }
  }
  return next(specifier, context)
}
`))

const here = path.dirname(fileURLToPath(import.meta.url))
const utilsDir = path.join(here, '..', 'server', 'utils')

const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'group-scope-'))
process.chdir(tmpDir)   // store-db 用 process.cwd()/data 定位库文件，必须先切目录再 import

const store = await import(pathToFileURL(path.join(utilsDir, 'store.ts')).href)
const { db } = await import(pathToFileURL(path.join(utilsDir, 'store-db.ts')).href)
const {
  isDeviceInAnyGroup, countDevicesInGroups, listDeviceGroupsOf, setDeviceGroups
} = await import(pathToFileURL(path.join(utilsDir, 'store-groups.ts')).href)
const { updateDeviceGroup, bulkSetGroup } = await import(pathToFileURL(path.join(utilsDir, 'store-devices.ts')).href)

let pass = 0
let fail = 0
const check = (name, ok, extra = '') => {
  if (ok) { pass++; console.log(`  [OK]   ${name}`) }
  else { fail++; console.log(`  [FAIL] ${name}${extra ? ' → ' + extra : ''}`) }
}

const now = new Date().toISOString()
const addDevice = (id, groupName = '') => {
  db.prepare(`INSERT INTO devices(device_id, first_seen, last_seen, app_version, group_name)
              VALUES (?, ?, ?, ?, ?)`).run(id, now, now, '2.1.1', groupName)
}
const addMember = (id, g) => {
  db.prepare('INSERT OR IGNORE INTO device_group_members(device_id, group_name, created_at) VALUES (?, ?, ?)')
    .run(id, g, now)
}

// ---------- 场景：一台设备同时属于 A 和 B，主分组（group_name）只有 A ----------
addDevice('DEV1', 'A')
addMember('DEV1', 'A')
addMember('DEV1', 'B')
addDevice('DEV2', 'B')
addDevice('DEV3', '')          // 无分组设备，用于反向断言

check('并集读取：DEV1 属于 A 与 B', JSON.stringify(listDeviceGroupsOf('DEV1')) === '["A","B"]',
  JSON.stringify(listDeviceGroupsOf('DEV1')))

check('按非主分组判定：DEV1 ∈ B', isDeviceInAnyGroup('DEV1', ['B']) === true)
check('按主分组判定：DEV1 ∈ A', isDeviceInAnyGroup('DEV1', ['A']) === true)
check('无关分组：DEV1 ∉ C', isDeviceInAnyGroup('DEV1', ['C']) === false)
check('空分组列表不命中', isDeviceInAnyGroup('DEV1', []) === false)
check('无分组设备不命中', isDeviceInAnyGroup('DEV3', ['A']) === false)

check('目标数：B 组 2 台（DEV1 走成员表 + DEV2 走主分组）', countDevicesInGroups(['B']) === 2,
  String(countDevicesInGroups(['B'])))
check('目标数：A∪B 去重 2 台（DEV1 只算一次）', countDevicesInGroups(['A', 'B']) === 2,
  String(countDevicesInGroups(['A', 'B'])))
check('目标数：空分组 0 台', countDevicesInGroups([]) === 0)

// ---------- 任务匹配：nginx 命令任务 scope=groups[B]，DEV1 必须能拉到 ----------
const task = {
  id: 'NGO-TEST-1', type: 'command', version: 'cmd-reload-test', action: 'reload',
  scope: { type: 'groups', groups: ['B'] }, force: false, status: 'active', createdAt: now
}
store.createNginxTask(task)
check('任务匹配：DEV1 能拉到发给 B 的任务', !!store.findNginxTaskForDevice('DEV1'))
check('任务匹配：DEV3 拉不到（不在 B）', store.findNginxTaskForDevice('DEV3') === null)
check('任务目标数 = 2', store.listNginxTasksWithStats().find(t => t.id === 'NGO-TEST-1')?.stats?.targetDevices === 2,
  JSON.stringify(store.listNginxTasksWithStats().find(t => t.id === 'NGO-TEST-1')?.stats))

// ---------- 写入：改单台分组必须清掉旧成员行 ----------
updateDeviceGroup('DEV1', 'C')
check('改分组后只剩 C（旧成员行不残留）', JSON.stringify(listDeviceGroupsOf('DEV1')) === '["C"]',
  JSON.stringify(listDeviceGroupsOf('DEV1')))
check('改分组后 A 组不再包含 DEV1', isDeviceInAnyGroup('DEV1', ['A']) === false)
check('不存在的设备返回 false', updateDeviceGroup('NO-SUCH', 'C') === false)

// ---------- 写入：批量改分组走同一条路径 ----------
const n = bulkSetGroup(['DEV1', 'DEV2', 'NO-SUCH'], 'D')
check('批量改分组：只统计真实存在的设备', n === 2, String(n))
check('批量后 DEV1 只剩 D', JSON.stringify(listDeviceGroupsOf('DEV1')) === '["D"]',
  JSON.stringify(listDeviceGroupsOf('DEV1')))
check('批量后 B 组已清空（两台都被移走）', countDevicesInGroups(['B']) === 0, String(countDevicesInGroups(['B'])))
check('批量后 D 组 2 台', countDevicesInGroups(['D']) === 2, String(countDevicesInGroups(['D'])))

// ---------- 写入：清空分组 ----------
setDeviceGroups('DEV2', [])
check('清空分组后 DEV2 不属于任何组', listDeviceGroupsOf('DEV2').length === 0,
  JSON.stringify(listDeviceGroupsOf('DEV2')))

console.log('')
console.log(`结果: ${pass} 通过, ${fail} 失败`)
process.exit(fail === 0 ? 0 : 1)
