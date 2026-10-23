import { fail } from '../../../utils/http-error'
import { saveScreenshot } from '../../../utils/store-screenshots'

/**
 * 终端截图上传（远程截屏链路的接收端）。
 *
 * 链路：后台下发 screenshot 任务 → 终端 CopyFromScreen 截主屏 →
 * POST 本端点（PNG 原始字节）→ 落盘 data/screenshots/{deviceId}/ →
 * 终端上报 stage=screenshot → 任务收敛 → 运维在设备详情页查看。
 *
 * 校验三道：terminal 鉴权中间件（X-Terminal-Key）→ PNG 签名 → 10MB 上限
 * （见 store-screenshots.ts）。body 是 PNG 原始字节而非 multipart——
 * 终端是 HttpClient 裸传，multipart 解析在这里没有额外价值。
 */
export default defineEventHandler(async (event) => {
  var query = getQuery(event)
  var deviceId = String(query.deviceId ?? '').trim()
  var taskId = String(query.taskId ?? '').trim()

  if (!deviceId) throw fail(400, '缺少 deviceId')
  if (!taskId) throw fail(400, '缺少 taskId')

  var png = await readRawBody(event, false) as Buffer | undefined
  if (!png || png.length === 0) throw fail(400, '缺少截图数据')

  try
  {
    var name = saveScreenshot(deviceId, taskId, png)
    return { code: 0, data: { deviceId, taskId, name } }
  }
  catch (ex: any)
  {
    throw fail(400, ex?.message ?? '截图保存失败')
  }
})
