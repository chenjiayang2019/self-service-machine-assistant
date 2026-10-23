import { fail } from '../../../../utils/http-error'
import { listScreenshots, readScreenshot } from '../../../../utils/store-screenshots'

/**
 * 设备截图查询（管理端）。
 *
 * 两种用法：
 *   GET /api/admin/system/screenshots/{deviceId}                    → 列表（新→旧，含 taskId/时间）
 *   GET /api/admin/system/screenshots/{deviceId}?name={文件名}       → 返回该张 PNG 内容
 *
 * 文件名做了格式白名单（防路径穿越），不存在返回 404。
 */
export default defineEventHandler((event) => {
  var deviceId = String(getRouterParam(event, 'deviceId') ?? '').trim()
  if (!deviceId) throw fail(400, '缺少 deviceId')

  var name = String(getQuery(event).name ?? '').trim()

  // 带 name → 返回 PNG 内容；不带 → 返回列表
  if (name)
  {
    var png = readScreenshot(deviceId, name)
    if (!png) throw fail(404, '截图不存在')

    setHeader(event, 'Content-Type', 'image/png')
    setHeader(event, 'Cache-Control', 'private, max-age=300')
    return png
  }

  var list = listScreenshots(deviceId)
  return {
    code: 0,
    data: {
      deviceId,
      items: list.map((x) => ({
        name: x.name,
        taskId: x.taskId,
        createdAt: x.createdAt,
        url: `/api/admin/system/screenshots/${deviceId}?name=${encodeURIComponent(x.name)}`
      }))
    }
  }
})
