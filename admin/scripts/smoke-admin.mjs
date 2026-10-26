// 控制中心 UI 冒烟（零测试依赖；puppeteer-core 可用时才跑）。
//
// 为什么需要它：有两类前端问题 tsc / 契约测试都盖不住——
//   1. tsc 只查 .ts、不解析 .vue：.vue script 里引用了不存在的变量，构建通过、
//      运行期渲染成纯文本「500 xxx is not defined」，**控制台一条错误都没有**；
//   2. 视觉/结构回归（列宽吃列、边框丢失）只能靠真实浏览器发现。
//
// 检查内容：13 条管理页 + 设备详情页逐页打开，断言
//   ① 无 console error；② 正文不是 500 / xxx is not defined 纯文本错误页；
//   ③ 正文含该页标题（顶栏标题来自 TITLE_RULES，等于顺带锁了标题表）；
//   ④ 多页签栏存在。
//
// 用法：
//   node admin/scripts/smoke-admin.mjs                  # 默认 http://localhost:3000
//   SMOKE_BASE=http://host:3000 node admin/scripts/smoke-admin.mjs
//
// 退出码：0=全部通过；1=有失败；2=跳过（服务没起 / 没有 puppeteer-core / 没有浏览器）。
//
// 启用方式（二选一）：
//   pnpm -C admin add -D puppeteer-core                 # 常规做法
//   SMOKE_PUPPETEER_DIR=<含 node_modules/puppeteer-core 的目录> node …  # 临时指定
//
// 浏览器：依次尝试 SMOKE_BROWSER 环境变量 → Edge/Chrome 常见安装路径；
// 都失败时尝试连接已开启远程调试的实例（127.0.0.1:9333，可用
// `msedge --headless=new --remote-debugging-port=9333` 提前拉起）。

import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const BASE = (process.env.SMOKE_BASE ?? 'http://localhost:3000').replace(/\/+$/, '')
const HERE = path.dirname(fileURLToPath(import.meta.url))
const REPO = path.join(HERE, '..', '..')

// 每页在正文中应出现的关键词（顶栏标题由 layouts/default.vue 的 TITLE_RULES 渲染）
const ROUTES = [
  ['/', '概览'],
  ['/devices', '设备台账'],
  ['/groups', '设备分组'],
  ['/upgrade', '程序管理'],
  ['/upgrade/publish', '发布程序升级'],
  ['/nginx', '前端管理'],
  ['/nginx/publish', '发布网页包'],
  ['/nginx/config', '前端配置编辑'],
  ['/system', '系统管理'],
  ['/system/publish', '下发系统命令'],
  ['/config', '终端配置'],
  ['/oplog', '操作日志'],
  ['/logs', '运行日志'],
  ['/accounts', '账号管理'],
  ['/roles', '角色权限'],
  ['/setup', '初始化指引']
]

const BROKEN_RE = /^\s*500\b|is not defined|Cannot read propert|Cannot access/

function readToken() {
  if (process.env.ADMIN_TOKEN) return process.env.ADMIN_TOKEN
  const p = path.join(REPO, 'admin', 'data', 'admin-token')
  try {
    return fs.readFileSync(p, 'utf8').trim()
  } catch {
    return ''
  }
}

async function loadPuppeteer() {
  try {
    return await import('puppeteer-core')
  } catch { /* admin 未装 devDependency，继续尝试环境变量指定的位置 */ }
  const dir = process.env.SMOKE_PUPPETEER_DIR
  if (dir) {
    try {
      const { createRequire } = await import('node:module')
      return createRequire(path.join(dir, 'package.json'))('puppeteer-core')
    } catch { /* 指定位置也没有 */ }
  }
  return null
}

async function getBrowser(puppeteer) {
  const candidates = [
    process.env.SMOKE_BROWSER,
    'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
    'C:/Program Files/Google/Chrome/Application/chrome.exe',
    process.env.LOCALAPPDATA ? `${process.env.LOCALAPPDATA}/Google/Chrome/Application/chrome.exe` : null
  ].filter(Boolean)

  for (const executablePath of candidates) {
    if (!fs.existsSync(executablePath)) continue
    try {
      return await puppeteer.launch({
        executablePath,
        headless: 'new',
        args: ['--no-sandbox', '--disable-gpu']
      })
    } catch { /* 换下一个来源 */ }
  }

  // 兜底：复用已开启远程调试的浏览器实例（本机曾出现 launch 失败但 connect 正常的情况）
  try {
    return await puppeteer.connect({ browserURL: 'http://127.0.0.1:9333', defaultViewport: null })
  } catch {
    return null
  }
}

function skip(reason) {
  console.log(`冒烟跳过：${reason}`)
  process.exit(2)
}

// ---------- 前置检查 ----------
const serverUp = await fetch(`${BASE}/login`).then(r => r.ok).catch(() => false)
if (!serverUp) skip(`控制中心未在 ${BASE} 运行（先 Start-ScheduledTask SSM-Admin-Console 或 node .output/server/index.mjs）`)

const puppeteerMod = await loadPuppeteer()
if (!puppeteerMod) skip('没有 puppeteer-core（pnpm -C admin add -D puppeteer-core，或设 SMOKE_PUPPETEER_DIR）')

const browser = await getBrowser(puppeteerMod)
if (!browser) skip('没有可用浏览器（装 Edge/Chrome，或提前拉起 --remote-debugging-port=9333 的实例）')

// ---------- 巡检 ----------
const TOKEN = readToken()
if (!TOKEN) skip('没有管理令牌（admin/data/admin-token 或 ADMIN_TOKEN）')

const page = await browser.newPage()
await page.setViewport({ width: 1440, height: 1000 })
await browser.setCookie({ name: 'adminToken', value: TOKEN, domain: new URL(BASE).hostname, path: '/' })

let bad = 0
const errsAll = []

for (const [route, marker] of ROUTES) {
  const errs = []
  const onErr = e => errs.push('[pageerror] ' + e.message)
  const onMsg = m => { if (m.type() === 'error') errs.push('[console] ' + m.text().slice(0, 140)) }
  page.on('pageerror', onErr)
  page.on('console', onMsg)

  try {
    await page.goto(BASE + route, { waitUntil: 'networkidle2' })
    await new Promise(r => setTimeout(r, 700))
  } catch (e) {
    bad++
    console.log(`ERR  ${route.padEnd(18)} 打开失败：${String(e.message).slice(0, 80)}`)
    page.off('pageerror', onErr)
    page.off('console', onMsg)
    continue
  }

  const body = await page.evaluate(() => document.body.innerText)
  const broken = BROKEN_RE.test(body)
  const hasMarker = body.includes(marker)
  const tabbar = await page.$('.tabbar')

  if (errs.length || broken || !hasMarker || !tabbar) bad++
  if (broken || !hasMarker) {
    console.log(`ERR  ${route.padEnd(18)} ${broken ? 'BROKEN:' + body.replace(/\s+/g, ' ').slice(0, 60) : `缺标记「${marker}」`}`)
  } else {
    console.log(`ok   ${route.padEnd(18)} 标记「${marker}」${tabbar ? ' · 页签' : ''}${errs.length ? ' · console:' + errs.length : ''}`)
  }
  errsAll.push(...errs.slice(0, 3))

  page.off('pageerror', onErr)
  page.off('console', onMsg)
}

// 设备详情页：从接口拿一台真实设备（没有设备就跳过该页）
try {
  const res = await fetch(`${BASE}/api/admin/devices`, { headers: { Authorization: `Bearer ${TOKEN}` } })
  const devices = (await res.json())?.data?.devices ?? []
  if (devices.length) {
    const id = encodeURIComponent(devices[0].deviceId)
    await page.goto(`${BASE}/devices/${id}`, { waitUntil: 'networkidle2' })
    // 详情页有二级异步数据（历史上报），多给一点渲染时间；偶发未就绪时再补测一次
    const grab = async () => {
      await new Promise(r => setTimeout(r, 1200))
      return page.evaluate(() => document.body.innerText)
    }
    let body = await grab()
    if (!(body.includes('设备详情') && !BROKEN_RE.test(body))) body = await grab()
    const broken = BROKEN_RE.exec(body)
    const okPage = body.includes('设备详情') && !broken
    if (!okPage) bad++
    const why = broken ? `BROKEN:${JSON.stringify(broken[0])}` : body.includes('设备详情') ? '未知原因' : '正文缺「设备详情」'
    console.log(`${okPage ? 'ok  ' : 'ERR '} /devices/:id       标记「设备详情」${okPage ? '' : '（' + why + '）body=' + body.replace(/\s+/g, ' ').slice(0, 80)}`)
  }
} catch { /* 设备列表拉不到就不查详情页 */ }

await page.close()
if (typeof browser.disconnect === 'function') await browser.disconnect()
else await browser.close()

console.log(bad ? `冒烟失败：${bad} 项异常` : '冒烟通过：全部路由无错误')
process.exit(bad ? 1 : 0)
