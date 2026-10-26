// 控制中心接口契约冒烟（零依赖，只用 Node 内置 fetch）
//
// 为什么需要它：有两类 bug 不会让接口报错、也不会让页面报错，只能靠肉眼发现——
//   1. 接口少返回字段：/api/admin/system/status 与 /api/admin/nginx/status 曾经只返回主分组
//      `group`、不返回 `groups`，而页面按 `groups` 渲染标签 ⇒ 分组列永远显示「-」；
//   2. 状态值拼错：任务状态是 active|success|cancelled（双 l），筛选项写成 canceled 会永远筛空。
//
// 用法：
//   node admin/scripts/test-admin-api.mjs            # 默认连 http://localhost:3000
//   ADMIN_BASE=http://host:3000 ADMIN_TOKEN=xxx node admin/scripts/test-admin-api.mjs
//
// 服务没起时直接以退出码 2 退出（让调用方区分「没环境」与「真失败」）。

import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const BASE = (process.env.ADMIN_BASE ?? 'http://localhost:3000').replace(/\/+$/, '')
const HERE = path.dirname(fileURLToPath(import.meta.url))

function readToken() {
  if (process.env.ADMIN_TOKEN) return process.env.ADMIN_TOKEN
  const p = path.join(HERE, '..', 'data', 'admin-token')
  if (fs.existsSync(p)) return fs.readFileSync(p, 'utf8').trim()
  return ''
}

const TOKEN = readToken()
let pass = 0
let fail = 0
const problems = []

function check(name, fn) {
  try {
    const r = fn()
    if (r === true || r === undefined) { pass++; return }
    fail++; problems.push(`${name}：${r}`)
  } catch (e) {
    fail++; problems.push(`${name}：抛异常 ${e?.message ?? e}`)
  }
}

async function checkAsync(name, fn) {
  let r
  try {
    r = await fn()
  } catch (e) {
    fail++; problems.push(`${name}：抛异常 ${e?.message ?? e}`); return
  }
  if (r === true || r === undefined) { pass++; return }
  fail++; problems.push(`${name}：${r}`)
}

async function get(url, withToken = true) {
  const res = await fetch(BASE + url, {
    headers: withToken && TOKEN ? { Authorization: `Bearer ${TOKEN}` } : {}
  })
  const text = await res.text()
  let json = null
  try { json = JSON.parse(text) } catch { /* 非 JSON 交给调用方判断 */ }
  return { status: res.status, json, text }
}

async function post(url, body) {
  const res = await fetch(BASE + url, {
    method: 'POST',
    headers: { Authorization: `Bearer ${TOKEN}`, 'Content-Type': 'application/json' },
    body: JSON.stringify(body ?? {})
  })
  const text = await res.text()
  let json = null
  try { json = JSON.parse(text) } catch { /* 同上 */ }
  return { status: res.status, json, text }
}

const TASK_STATUS = new Set(['active', 'success', 'cancelled'])

/** 设备视图必须同时有 group（主分组，兼容旧字段）与 groups（完整归属），否则页面按 groups 渲染会显示空 */
function checkDeviceShape(where, d) {
  if (typeof d?.deviceId !== 'string' || !d.deviceId) return `${where}: deviceId 缺失`
  if (!Array.isArray(d.groups)) return `${where}: 缺 groups 数组（页面分组列会恒显示 -）`
  if (d.groups.some(g => typeof g !== 'string')) return `${where}: groups 含非字符串项`
  if (typeof d.group !== 'string') return `${where}: 缺 group 字段`
  return true
}

function checkTasks(where, list) {
  if (!Array.isArray(list)) return `${where}: 不是数组`
  for (const t of list) {
    if (typeof t?.id !== 'string') return `${where}: 任务缺 id`
    if (!TASK_STATUS.has(t.status)) return `${where}: 任务 ${t.id} 状态值非法 → ${JSON.stringify(t.status)}`
    if (!t.scope || typeof t.scope.type !== 'string') return `${where}: 任务 ${t.id} 缺 scope.type`
  }
  return true
}

// ---------- 0. 服务可达 ----------
let probe
try {
  probe = await fetch(BASE + '/login')
} catch {
  console.error(`连不上 ${BASE}，跳过接口契约冒烟（这不是失败，是没环境）`)
  process.exit(2)
}
if (probe.status !== 200) {
  console.error(`${BASE}/login 返回 ${probe.status}，服务未就绪，跳过`)
  process.exit(2)
}
if (!TOKEN) {
  console.error('没有 admin token（admin/data/admin-token 不存在且未设 ADMIN_TOKEN），跳过')
  process.exit(2)
}

// ---------- 1. 鉴权 ----------
await checkAsync('未带 token 的管理接口应 401', async () => {
  const r = await get('/api/admin/devices', false)
  return r.status === 401 ? true : `期望 401，实际 ${r.status}`
})

// ---------- 2. 设备列表 ----------
const dev = await get('/api/admin/devices')
check('GET /api/admin/devices 结构', () => {
  if (dev.status !== 200) return `HTTP ${dev.status}`
  const list = dev.json?.data?.devices
  if (!Array.isArray(list)) return 'data.devices 不是数组'
  if (typeof dev.json?.data?.total !== 'number') return 'data.total 不是数字'
  for (const d of list) {
    const r = checkDeviceShape('devices', d)
    if (r !== true) return r
  }
  return true
})

// ---------- 3. 两个状态接口必须带 groups ----------
for (const url of ['/api/admin/system/status', '/api/admin/nginx/status']) {
  const r = await get(url)
  check(`GET ${url} 带 groups`, () => {
    if (r.status !== 200) return `HTTP ${r.status}`
    const list = r.json?.data?.devices
    if (!Array.isArray(list)) return 'data.devices 不是数组'
    for (const d of list) {
      const bad = checkDeviceShape(url, d)
      if (bad !== true) return bad
    }
    return true
  })
}

// ---------- 4. 分组列表 ----------
const grp = await get('/api/admin/groups')
check('GET /api/admin/groups 结构', () => {
  if (grp.status !== 200) return `HTTP ${grp.status}`
  if (!Array.isArray(grp.json?.data?.groups)) return 'data.groups 不是数组'
  for (const g of grp.json.data.groups) {
    if (typeof g?.name !== 'string') return '分组缺 name'
    if (typeof g?.deviceCount !== 'number') return `分组 ${g.name} 缺 deviceCount（页面会显示「undefined 台」）`
  }
  return true
})

// ---------- 5. 三类任务的状态值必须在枚举内 ----------
for (const [name, url] of [
  ['升级', '/api/admin/upgrade/tasks'],
  ['前端', '/api/admin/nginx/tasks'],
  ['系统', '/api/admin/system/tasks']
]) {
  const r = await get(url)
  check(`GET ${url}（${name}任务）`, () => {
    if (r.status !== 200) return `HTTP ${r.status}`
    return checkTasks(url, r.json?.data?.tasks)
  })
}

// ---------- 6. 审计日志清理接口不能被非法输入带偏 ----------
// 真实事故：clear.post.ts 原来写 `Number(body?.beforeDays ?? 0)`，而 store 里又 `Number(NaN) || 0`，
// 于是 beforeDays 拼错/漏传/传 null 都会退化成 0 = 清空全部。实测 {beforeDays:"abc"} → 200 且删 105 行。
// 这条断言只发非法请求（修好后必然 400、什么都不删），不会破坏数据。
const totalBefore = (await get('/api/admin/oplog?page=1&pageSize=1')).json?.data?.total
await checkAsync('POST /api/admin/oplog/clear 非法 beforeDays 必须 400 且不删日志', async () => {
  const r = await post('/api/admin/oplog/clear', { beforeDays: 'abc' })
  if (r.status !== 400) return `期望 400，实际 ${r.status}（非法值被当成「清空全部」了）`
  const totalAfter = (await get('/api/admin/oplog?page=1&pageSize=1')).json?.data?.total
  if (typeof totalBefore === 'number' && totalAfter !== totalBefore) {
    return `非法请求把审计日志从 ${totalBefore} 条删到 ${totalAfter} 条`
  }
  return true
})

// ---------- 7. 配置作用域不能被拼错带偏 ----------
// 真实事故：config/set|batch|delete 原来都写 `body?.scope === 'device' ? 'device' : 'global'`，
// 把 scope 拼成 'devcie' 不会报错，而是静默写到**全局** —— 一条只该给单台设备的配置会下发给全部终端
// （实测把 reporting.deviceName 写进了 global，等于给所有终端改名）。delete 更狠：会删掉全局默认值。
// 这两条只发非法请求，修好后必然 400、不产生任何写入。
for (const [name, url, payload] of [
  ['set', '/api/admin/config/set', { scope: 'devcie', deviceId: 'SM-TEST', key: 'reporting.enabled', value: false }],
  ['delete', '/api/admin/config/delete', { scope: 'devcie', deviceId: 'SM-TEST', key: 'reporting.enabled' }],
  ['batch', '/api/admin/config/batch', { scope: 'devcie', deviceId: 'SM-TEST', items: { 'reporting.enabled': false } }]
]) {
  await checkAsync(`POST ${url} 未知 scope 必须 400（${name}）`, async () => {
    const r = await post(url, payload)
    return r.status === 400 ? true : `期望 400，实际 ${r.status}（会静默写到全局）`
  })
}

// ---------- 8. 任务下发范围 scopeType 不能靠兜底 ----------
// 原实现 `['all','deviceIds','groups'].includes(body?.scopeType) ? body?.scopeType : 'all'`：
// 拼成 'group' / 'devices' 或干脆不传 → 静默按「全部终端」下发。对 reboot / shutdown 等于让机群重启。
// 这里只发非法请求（修好后全部 400，不会创建任何任务）。
//
// 注意每个 payload 都必须把 scopeType **之前**的必填项填齐，否则会被别的校验提前拦掉，
// 断言变成「反正 400 了就算过」——第一次手测就踩了这个坑：8 条里 3 条其实是「configText 不能为空」。
// 所以下面除了断言 400，还要断言报错信息里出现 scopeType。
for (const [name, url, payload] of [
  ['系统命令-拼错', '/api/admin/system/publish-command', { action: 'reboot', scopeType: 'group' }],
  ['系统命令-缺失', '/api/admin/system/publish-command', { action: 'reboot' }],
  ['系统命令-大小写错', '/api/admin/system/publish-command', { action: 'reboot', scopeType: 'ALL' }],
  ['前端命令-拼错', '/api/admin/nginx/publish-command', { action: 'reload', scopeType: 'devices' }],
  ['前端配置-拼错', '/api/admin/nginx/publish-config', { configText: 'server { listen 8080; }', scopeType: 'devcie' }],
  ['前端网页-拼错', '/api/admin/nginx/publish-web', { version: '99.0.0', packageUrl: '/uploads/not-exist.zip', scopeType: 'host' }],
  ['升级-拼错', '/api/admin/upgrade/publish', { version: '9.9.9', packageUrl: '/packages/x.zip', scopeType: 'group' }]
]) {
  await checkAsync(`POST ${url} scopeType 非法必须 400（${name}）`, async () => {
    const r = await post(url, payload)
    if (r.status !== 400) return `期望 400，实际 ${r.status}（会静默按「全部终端」下发）`
    const msg = r.json?.data?.message ?? r.json?.message ?? ''
    if (!/scopeType/.test(msg)) return `虽然 400，但报的是「${msg}」——请求没走到作用域校验，这条断言是假通过`
    return true
  })
}

// ---------- 9. 前端配置编辑页的请求体契约 ----------
// 真实事故：/nginx/config 页「校验并下发」发的是 { deviceId, config }，而接口读 configText + scopeType/deviceIds，
// 于是每次点击都 400「configText 不能为空」——按钮一直是死的，且旧逻辑还会把「只给了 deviceId」当成全部终端。
// 这条断言的报错文案必须点名 configText，否则说明接口悄悄改了字段名而页面没跟上。
await checkAsync('POST /api/admin/nginx/publish-config 旧页面形状必须 400 且点名 configText', async () => {
  const r = await post('/api/admin/nginx/publish-config', { deviceId: 'SM-TEST', config: 'server { listen 8080; }' })
  if (r.status !== 400) return `期望 400，实际 ${r.status}（不认识字段名却没报错，问题会被藏起来）`
  const msg = r.json?.data?.message ?? r.json?.message ?? ''
  return /configText/.test(msg) ? true : `400 但报的是「${msg}」，没有点名字段名`
})

// ---------- 10. 只读令牌：能看不能写 ----------
// 只读令牌是可选配置（data/admin-token-readonly 或 NUXT_ADMIN_TOKEN_READONLY），
// 不配置时该角色不存在、鉴权行为与旧版一致。测试自己创建/删除该文件；
// 服务端每个请求都重新读文件（不走缓存），所以无需重启进程。
const RO_FILE = path.join(HERE, '..', 'data', 'admin-token-readonly')
const RO_TOKEN = `ro-test-${Date.now().toString(36)}`
fs.writeFileSync(RO_FILE, RO_TOKEN, { mode: 0o600 })
try {
  await checkAsync('只读令牌 GET 放行（能看）', async () => {
    const res = await fetch(`${BASE}/api/admin/upgrade/tasks`, {
      headers: { Authorization: `Bearer ${RO_TOKEN}` }
    })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
  })

  await checkAsync('只读令牌 POST 必须 403（不能写）', async () => {
    const res = await fetch(`${BASE}/api/admin/system/publish-command`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${RO_TOKEN}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ action: 'restart-program', scopeType: 'all' })
    })
    if (res.status !== 403) return `期望 403，实际 ${res.status}`
    const body = await res.json().catch(() => ({}))
    const msg = body?.data?.message ?? body?.message ?? ''
    if (!/只读/.test(msg)) return `403 了但文案没说明是只读限制：「${msg}」`
  })

  await checkAsync('me 端点对只读令牌返回 readonly 角色', async () => {
    const res = await fetch(`${BASE}/api/admin/me`, {
      headers: { Authorization: `Bearer ${RO_TOKEN}` }
    })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
    const body = await res.json()
    if (body?.data?.role !== 'readonly') return `期望 role=readonly，实际 ${JSON.stringify(body)}`
  })

  await checkAsync('me 端点对管理员令牌返回 admin 角色', async () => {
    const res = await fetch(`${BASE}/api/admin/me`, {
      headers: { Authorization: `Bearer ${TOKEN}` }
    })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
    const body = await res.json()
    if (body?.data?.role !== 'admin') return `期望 role=admin，实际 ${JSON.stringify(body)}`
  })

  await checkAsync('管理员令牌写操作不受影响（避免误伤）', async () => {
    // 用一个必然 400 的非法请求确认「管理员能走到业务校验」而不是被写拦截挡在门外
    const res = await fetch(`${BASE}/api/admin/system/publish-command`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${TOKEN}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ action: 'reboot', scopeType: '__bad__' })
    })
    if (res.status !== 400) return `期望 400（scopeType 校验），实际 ${res.status} —— 管理员写操作可能被误拦`
  })
} finally {
  try { fs.rmSync(RO_FILE, { force: true }) } catch { /* 清理失败不影响结论 */ }
}

// ---------- 11. 账号与角色：建号 → 会话登录 → 角色权限 → 停用踢下线 ----------
const QA_USER = `qa-${Date.now().toString(36)}`
const QA_PASS = 'qa-pass-12345'
let qaSession = ''
try {
  await checkAsync('管理员密钥走登录接口（用户名 admin）', async () => {
    const res = await fetch(`${BASE}/api/admin/login`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ username: 'admin', password: TOKEN })
    })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
    const body = await res.json()
    if (body?.data?.role !== 'admin' || body?.data?.kind !== 'master') {
      return `期望 role=admin/kind=master，实际 ${JSON.stringify(body?.data)}`
    }
  })

  await checkAsync('管理员可建号（editor 角色）', async () => {
    const res = await fetch(`${BASE}/api/admin/accounts`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${TOKEN}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ username: QA_USER, password: QA_PASS, role: 'editor', note: '契约测试' })
    })
    if (res.status !== 200) return `期望 200，实际 ${res.status}：${JSON.stringify(await res.json().catch(() => ({}))).slice(0, 120)}`
    // 回归：建号返回体绝不能带口令哈希
    const body = await res.json().catch(() => ({}))
    if (JSON.stringify(body).includes('password_hash')) return '返回体泄露了 password_hash'
  })

  await checkAsync('错误口令登录必须 401', async () => {
    const res = await fetch(`${BASE}/api/admin/login`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ username: QA_USER, password: 'wrong-pass-1' })
    })
    if (res.status !== 401) return `期望 401，实际 ${res.status}`
  })

  await checkAsync('账号密码登录签发会话（editor）', async () => {
    const res = await fetch(`${BASE}/api/admin/login`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ username: QA_USER, password: QA_PASS })
    })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
    const body = await res.json()
    qaSession = body?.data?.token ?? ''
    if (!qaSession) return '未返回会话令牌'
    if (body?.data?.role !== 'editor') return `期望 role=editor，实际 ${body?.data?.role}`
  })

  await checkAsync('会话可查看（GET 放行）', async () => {
    const res = await fetch(`${BASE}/api/admin/upgrade/tasks`, { headers: { Authorization: `Bearer ${qaSession}` } })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
  })

  await checkAsync('editor 无系统命令权限（publish.system → 403）', async () => {
    const res = await fetch(`${BASE}/api/admin/system/publish-command`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${qaSession}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ action: 'restart-program', scopeType: 'all' })
    })
    if (res.status !== 403) return `期望 403，实际 ${res.status}`
  })

  await checkAsync('editor 有升级发布权限（走到业务校验 400 而非 403）', async () => {
    const res = await fetch(`${BASE}/api/admin/upgrade/publish`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${qaSession}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({})
    })
    if (res.status !== 400) return `期望 400（业务校验），实际 ${res.status} —— editor 的 publish.upgrade 可能被误拦`
  })

  await checkAsync('me 返回账号身份与 hasAccounts', async () => {
    const res = await fetch(`${BASE}/api/admin/me`, { headers: { Authorization: `Bearer ${qaSession}` } })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
    const body = await res.json()
    if (body?.data?.username !== QA_USER) return `期望 username=${QA_USER}，实际 ${JSON.stringify(body?.data?.username)}`
    if (body?.data?.hasAccounts !== true) return '期望 hasAccounts=true'
  })

  await checkAsync('停用账号立即踢下线（会话作废 401）', async () => {
    const list = await fetch(`${BASE}/api/admin/accounts`, { headers: { Authorization: `Bearer ${TOKEN}` } })
    const row = ((await list.json())?.data?.accounts ?? []).find(a => a.username === QA_USER)
    if (!row) return '建号后列表里找不到该账号'
    const dis = await fetch(`${BASE}/api/admin/accounts/${row.id}`, {
      method: 'PATCH',
      headers: { Authorization: `Bearer ${TOKEN}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ action: 'disable' })
    })
    if (dis.status !== 200) return `停用请求失败 ${dis.status}`
    const res = await fetch(`${BASE}/api/admin/upgrade/tasks`, { headers: { Authorization: `Bearer ${qaSession}` } })
    if (res.status !== 401) return `停用后会话期望 401，实际 ${res.status}`
  })

  await checkAsync('清理：删除测试账号', async () => {
    const list = await fetch(`${BASE}/api/admin/accounts`, { headers: { Authorization: `Bearer ${TOKEN}` } })
    const row = ((await list.json())?.data?.accounts ?? []).find(a => a.username === QA_USER)
    if (!row) return '未找到（可能已被清理）'
    const del = await fetch(`${BASE}/api/admin/accounts/${row.id}`, {
      method: 'DELETE', headers: { Authorization: `Bearer ${TOKEN}` }
    })
    if (del.status !== 200) return `删除失败 ${del.status}`
  })
} catch (e) {
  await checkAsync('账号用例组异常', async () => { throw String(e && e.message || e) })
}

// ---------- 12. 初始化指引：状态聚合 + 初始化动作（只读令牌 / 终端密钥 / 立即备份） ----------
try {
  await checkAsync('初始化状态聚合（库/账号/备份/终端密钥）', async () => {
    const res = await fetch(`${BASE}/api/admin/setup/status`, { headers: { Authorization: `Bearer ${TOKEN}` } })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
    const d = (await res.json())?.data ?? {}
    if (!d.server?.dbDriver) return '缺 server.dbDriver'
    if (d.server?.schemaReady !== true) return `schema 未就绪：v${d.server?.schemaVersion}/${d.server?.latestSchema}`
    if (typeof d.accounts?.total !== 'number') return '缺 accounts.total'
    if (!d.terminalKey?.mode) return '缺 terminalKey.mode'
    if (typeof d.backup?.count !== 'number') return '缺 backup.count'
    if (typeof d.devices?.total !== 'number') return '缺 devices.total'
  })

  let roToken = ''
  await checkAsync('生成只读令牌（明文只返回一次）', async () => {
    const res = await fetch(`${BASE}/api/admin/setup/readonly-token`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${TOKEN}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ action: 'generate' })
    })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
    roToken = (await res.json())?.data?.token ?? ''
    if (!roToken || roToken.length < 32) return '未返回足够长的令牌'
  })

  await checkAsync('新生成的只读令牌可查看、不可写', async () => {
    const get = await fetch(`${BASE}/api/admin/upgrade/tasks`, { headers: { Authorization: `Bearer ${roToken}` } })
    if (get.status !== 200) return `GET 期望 200，实际 ${get.status}`
    const post = await fetch(`${BASE}/api/admin/system/publish-command`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${roToken}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ action: 'restart-program', scopeType: 'all' })
    })
    if (post.status !== 403) return `写操作期望 403，实际 ${post.status}`
  })

  await checkAsync('吊销只读令牌后立即 401', async () => {
    const revoke = await fetch(`${BASE}/api/admin/setup/readonly-token`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${TOKEN}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ action: 'revoke' })
    })
    if (revoke.status !== 200) return `吊销请求失败 ${revoke.status}`
    const res = await fetch(`${BASE}/api/admin/upgrade/tasks`, { headers: { Authorization: `Bearer ${roToken}` } })
    if (res.status !== 401) return `吊销后期望 401，实际 ${res.status}`
  })

  await checkAsync('终端密钥切硬模式→状态变 hard→切回软模式', async () => {
    const toHard = await fetch(`${BASE}/api/admin/setup/terminal-key`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${TOKEN}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ mode: 'hard' })
    })
    if (toHard.status !== 200) return `切硬模式失败 ${toHard.status}`
    const st = await fetch(`${BASE}/api/admin/setup/status`, { headers: { Authorization: `Bearer ${TOKEN}` } })
    const mode = (await st.json())?.data?.terminalKey?.mode
    // 无论断言结果如何，必须切回软模式，避免影响其它终端
    const back = await fetch(`${BASE}/api/admin/setup/terminal-key`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${TOKEN}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ mode: 'soft' })
    })
    if (back.status !== 200) return `切回软模式失败 ${back.status}`
    if (mode !== 'hard') return `切硬模式后状态应为 hard，实际 ${mode}`
  })

  await checkAsync('立即备份（SQLite）产出可识别文件', async () => {
    const res = await fetch(`${BASE}/api/admin/setup/backup`, {
      method: 'POST', headers: { Authorization: `Bearer ${TOKEN}` }
    })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
    const d = (await res.json())?.data ?? {}
    if (!/^admin-db-.*\.db$/.test(String(d.file ?? ''))) return `文件名不符合预期：${d.file}`
    if (!(Number(d.size) > 0)) return '备份体积为 0'
  })
} catch (e) {
  await checkAsync('初始化用例组异常', async () => { throw String(e && e.message || e) })
}

// ---------- 13. 初始化自检 ----------
try {
  await checkAsync('一键自检返回八项且结构完整', async () => {
    const res = await fetch(`${BASE}/api/admin/setup/self-check`, {
      method: 'POST', headers: { Authorization: `Bearer ${TOKEN}` }
    })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
    const d = (await res.json())?.data ?? {}
    const keys = (d.items ?? []).map(i => i.key)
    const expect = ['schema', 'accounts', 'permMap', 'roles', 'build', 'backup', 'terminalKey', 'oplog']
    for (const k of expect) if (!keys.includes(k)) return `缺检查项 ${k}`
    if (typeof d.ok !== 'boolean') return '缺 ok 字段'
    for (const it of d.items) {
      if (!it.label || typeof it.ok !== 'boolean' || !it.detail) return `检查项 ${it.key} 字段不全`
    }
  })

  await checkAsync('自检结果留痕：最近自检列表可查（含时间/结果/操作者）', async () => {
    const res = await fetch(`${BASE}/api/admin/setup/self-checks?limit=5`, {
      headers: { Authorization: `Bearer ${TOKEN}` }
    })
    if (res.status !== 200) return `期望 200，实际 ${res.status}`
    const items = (await res.json())?.data?.items ?? []
    if (!items.length) return '刚刚跑过自检却查不到历史记录'
    const row = items[0]
    if (!row.ts || typeof row.ok !== 'boolean' || !Array.isArray(row.failed)) return `记录字段不全：${JSON.stringify(row)}`
    if (!row.actor) return '记录缺操作者（actor）'
  })

  await checkAsync('自检的权限映射项必须通过（新增写接口忘登记会在这里暴露）', async () => {
    const res = await fetch(`${BASE}/api/admin/setup/self-check`, {
      method: 'POST', headers: { Authorization: `Bearer ${TOKEN}` }
    })
    const items = (await res.json())?.data?.items ?? []
    const perm = items.find(i => i.key === 'permMap')
    if (!perm) return '没有 permMap 检查项'
    if (!perm.ok) return perm.detail
  })
} catch (e) {
  await checkAsync('自检用例组异常', async () => { throw String(e && e.message || e) })
}

// ---------- 14. 角色 CRUD：自定义角色可增删改，管理员锁定，占用中禁止删除 ----------
// 角色从「代码里写死的三档」改成数据库表后，最容易坏的是三件事：
//   1) 管理员被误改/误删（权限锁死的最后一道闸）；
//   2) 删除仍有账号的角色 → 账号的 role 变成孤儿，永远无写权限且页面显示 key；
//   3) 创建的权限点拼错 → 角色存在但永远匹配不上。
const QA_ROLE_LABEL = `qa-role-${Date.now().toString(36)}`
const QA_ROLE_USER = `qa-role-user-${Date.now().toString(36)}`.slice(0, 32)
const QA_ROLE_PASS = 'qa-pass-12345'
let qaRoleKey = ''
let qaRoleUserId = 0

async function api(method, url, body) {
  const res = await fetch(BASE + url, {
    method,
    headers: { Authorization: `Bearer ${TOKEN}`, 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body)
  })
  const text = await res.text()
  let json = null
  try { json = JSON.parse(text) } catch { /* 非 JSON */ }
  return { status: res.status, json, text }
}

try {
  const listed = await api('GET', '/api/admin/roles')
  await checkAsync('GET /api/admin/roles 含内置三角色且管理员锁定', async () => {
    if (listed.status !== 200) return `期望 200，实际 ${listed.status}`
    const d = listed.json?.data ?? {}
    const list = d.roles ?? []
    for (const key of ['admin', 'editor', 'readonly']) {
      const r = list.find(x => x.key === key)
      if (!r) return `缺内置角色 ${key}`
      if (!r.builtin) return `${key} 未标记为内置`
    }
    const admin = list.find(x => x.key === 'admin')
    if (!admin.locked) return '管理员角色未锁定（可被改/删）'
    const total = Object.keys(d.permissions ?? {}).length
    if (admin.permissions.length !== total) {
      return `管理员权限不是全部：${admin.permissions.length}/${total}`
    }
    if (typeof admin.accountCount !== 'number') return '角色缺 accountCount（页面账号数列会显示 undefined）'
  })

  await checkAsync('创建自定义角色（权限点原样返回）', async () => {
    const r = await api('POST', '/api/admin/roles', { label: QA_ROLE_LABEL, permissions: ['view', 'publish.upgrade'] })
    if (r.status !== 200) return `期望 200，实际 ${r.status}：${r.text.slice(0, 120)}`
    const role = r.json?.data?.role
    qaRoleKey = role?.key ?? ''
    if (!qaRoleKey.startsWith('custom_')) return `自定义角色 key 不符合预期：${qaRoleKey}`
    if (role.builtin || role.locked) return '自定义角色不应是内置/锁定'
    if (!role.permissions.includes('publish.upgrade')) return `权限点丢失：${JSON.stringify(role.permissions)}`
  })

  await checkAsync('编辑自定义角色权限（PATCH）', async () => {
    if (!qaRoleKey) return '上一步未创建角色'
    const r = await api('PATCH', `/api/admin/roles/${encodeURIComponent(qaRoleKey)}`, {
      permissions: ['view', 'publish.nginx']
    })
    if (r.status !== 200) return `期望 200，实际 ${r.status}：${r.text.slice(0, 120)}`
    const perms = r.json?.data?.role?.permissions ?? []
    if (!perms.includes('publish.nginx') || perms.includes('publish.upgrade')) {
      return `权限未按预期更新：${JSON.stringify(perms)}`
    }
  })

  await checkAsync('角色名称重复必须 400', async () => {
    const r = await api('POST', '/api/admin/roles', { label: QA_ROLE_LABEL, permissions: ['view'] })
    if (r.status !== 400) return `期望 400，实际 ${r.status}`
    const msg = r.json?.data?.message ?? r.json?.message ?? ''
    if (!/已存在/.test(msg)) return `400 但文案没说明重复：「${msg}」`
  })

  await checkAsync('修改管理员权限必须 400（默认管理员权限不可删除）', async () => {
    const r = await api('PATCH', '/api/admin/roles/admin', { permissions: [] })
    if (r.status !== 400) return `期望 400，实际 ${r.status}（管理员权限被改了）`
    const after = await api('GET', '/api/admin/roles')
    const admin = (after.json?.data?.roles ?? []).find(x => x.key === 'admin')
    const total = Object.keys(after.json?.data?.permissions ?? {}).length
    if (!admin || admin.permissions.length !== total) return '管理员权限被改动后不是全部权限点'
  })

  await checkAsync('删除管理员角色必须 400', async () => {
    const r = await api('DELETE', '/api/admin/roles/admin')
    if (r.status !== 400) return `期望 400，实际 ${r.status}（管理员角色被删了）`
  })

  await checkAsync('仍有账号使用的角色禁止删除（400 且点名账号）', async () => {
    if (!qaRoleKey) return '自定义角色未创建'
    const acc = await api('POST', '/api/admin/accounts', {
      username: QA_ROLE_USER, password: QA_ROLE_PASS, role: qaRoleKey, note: '契约测试'
    })
    if (acc.status !== 200) return `建号失败 ${acc.status}：${acc.text.slice(0, 120)}`
    qaRoleUserId = Number(acc.json?.data?.account?.id ?? 0)
    const del = await api('DELETE', `/api/admin/roles/${encodeURIComponent(qaRoleKey)}`)
    if (del.status !== 400) return `期望 400，实际 ${del.status}（账号的角色变成孤儿）`
    const msg = del.json?.data?.message ?? del.json?.message ?? ''
    if (!/账号/.test(msg)) return `400 但文案没提到占用账号：「${msg}」`
  })
} catch (e) {
  await checkAsync('角色用例组异常', async () => { throw String((e && e.message) || e) })
} finally {
  try {
    if (qaRoleUserId) {
      await api('DELETE', `/api/admin/accounts/${qaRoleUserId}`)
    } else {
      const list = await api('GET', '/api/admin/accounts')
      const row = (list.json?.data?.accounts ?? []).find(a => a.username === QA_ROLE_USER)
      if (row) await api('DELETE', `/api/admin/accounts/${row.id}`)
    }
    if (qaRoleKey) await api('DELETE', `/api/admin/roles/${encodeURIComponent(qaRoleKey)}`)
  } catch { /* 清理失败不影响结论 */ }
}

// ---------- 汇总 ----------
console.log(`  结果: ${pass} 通过, ${fail} 失败`)
if (fail) {
  for (const p of problems) console.log(`    - ${p}`)
  process.exit(1)
}
process.exit(0)
