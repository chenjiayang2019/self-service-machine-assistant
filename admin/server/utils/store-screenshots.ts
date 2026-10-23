import fs from 'node:fs'
import path from 'node:path'

/**
 * 截图的存储与查询（文件系统，不进数据库）。
 *
 * 为什么不进库：截图是**诊断快照**而非业务数据——生命周期短（只看最近几张）、
 * 体积大（PNG 数 MB），进库只会把 admin.db 撑爆且没有查询价值。
 * 目录即索引：data/screenshots/{deviceId}/{时间戳}-{taskId}.png，
 * 每设备只保留最近 KEEP_PER_DEVICE 张，旧的写入时顺手清理。
 */

const ROOT = path.join(process.cwd(), 'data', 'screenshots')

/** 每设备保留的最近截图张数（旧的自动清理） */
export const KEEP_PER_DEVICE = 5

/** 截图文件名格式：{yyyyMMdd-HHmmss}-{taskId}.png（taskId 来自后台任务系统，字符安全） */
const NAME_PATTERN = /^\d{8}-\d{6}-[A-Za-z0-9]+\.png$/

/** PNG 文件签名（防伪造上传：只认真 PNG） */
export const PNG_SIGNATURE = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a])

export function isPng(buffer: Buffer): boolean {
  return buffer.length > 8 && buffer.subarray(0, 8).equals(PNG_SIGNATURE)
}

function deviceDir(deviceId: string): string {
  // deviceId 来自终端上报/后台库，仍做一次防穿越兜底
  if (!/^[A-Za-z0-9_-]+$/.test(deviceId)) throw new Error(`非法设备标识：${deviceId}`)
  return path.join(ROOT, deviceId)
}

/** 保存一张截图；返回文件名。超出保留张数时清理最旧的 */
export function saveScreenshot(deviceId: string, taskId: string, png: Buffer): string {
  if (!isPng(png)) throw new Error('不是有效的 PNG 数据')
  if (png.length > 10 * 1024 * 1024) throw new Error('截图超过 10MB 上限')

  var dir = deviceDir(deviceId)
  fs.mkdirSync(dir, { recursive: true })

  var now = new Date()
  var pad = (n: number, w = 2) => String(n).padStart(w, '0')
  var name =
    `${now.getFullYear()}${pad(now.getMonth() + 1)}${pad(now.getDate())}` +
    `-${pad(now.getHours())}${pad(now.getMinutes())}${pad(now.getSeconds())}-${taskId}.png`

  // taskId 来自后台任务系统（SYO 前缀 + 数字），仍兜底替换非法字符
  var safeTask = taskId.replace(/[^A-Za-z0-9]/g, '')
  name = name.replace(taskId, safeTask)

  fs.writeFileSync(path.join(dir, name), png)
  cleanupOld(dir)
  return name
}

/** 列出某设备的截图（新→旧），附带创建时间 */
export function listScreenshots(deviceId: string): Array<{ name: string, taskId: string, createdAt: string }> {
  var dir = deviceDir(deviceId)
  if (!fs.existsSync(dir)) return []

  return fs
    .readdirSync(dir)
    .filter((n) => NAME_PATTERN.test(n))
    .sort()
    .reverse()
    .map((name) => {
      var m = /^(\d{8})-(\d{6})-(.+)\.png$/.exec(name)
      var t = m ? `${m[1].slice(0, 4)}-${m[1].slice(4, 6)}-${m[1].slice(6, 8)} ${m[2].slice(0, 2)}:${m[2].slice(2, 4)}:${m[2].slice(4, 6)}` : ''
      return { name, taskId: m ? m[3] : '', createdAt: t }
    })
}

/** 读取截图内容；不存在返回 null */
export function readScreenshot(deviceId: string, name: string): Buffer | null {
  if (!NAME_PATTERN.test(name)) return null
  var p = path.join(deviceDir(deviceId), name)
  if (!fs.existsSync(p)) return null
  return fs.readFileSync(p)
}

/** 清理超出保留张数的旧截图 */
function cleanupOld(dir: string) {
  var files = fs
    .readdirSync(dir)
    .filter((n) => NAME_PATTERN.test(n))
    .sort()
  while (files.length > KEEP_PER_DEVICE)
  {
    var oldest = files.shift()
    if (!oldest) break
    try { fs.unlinkSync(path.join(dir, oldest)) } catch { /* 并发删除忽略 */ }
  }
}
