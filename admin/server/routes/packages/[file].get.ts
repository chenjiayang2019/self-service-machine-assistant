import fs from 'node:fs'
import path from 'node:path'
import { getPackageDir } from '../../utils/store'

// 升级包下载（支持 HTTP Range 断点续传）
export default defineEventHandler(async (event) => {
  const name = path.basename(getRouterParam(event, 'file') ?? '')
  if (!name || name.startsWith('.')) {
    throw createError({ statusCode: 404, statusMessage: 'Not Found' })
  }

  const filePath = path.join(getPackageDir(), name)
  if (!fs.existsSync(filePath)) {
    throw createError({ statusCode: 404, statusMessage: 'Package not found' })
  }

  const stat = fs.statSync(filePath)
  const total = stat.size
  const rangeHeader = getHeader(event, 'range')

  setResponseHeaders(event, {
    'Accept-Ranges': 'bytes',
    'Content-Type': 'application/zip',
    'Content-Disposition': `attachment; filename="${name}"`
  })

  if (rangeHeader) {
    const match = /bytes=(\d*)-(\d*)/.exec(rangeHeader)
    if (match) {
      const start = match[1] ? parseInt(match[1], 10) : 0
      const end = match[2] ? Math.min(parseInt(match[2], 10), total - 1) : total - 1
      if (start >= total || start > end) {
        setResponseHeaders(event, { 'Content-Range': `bytes */${total}` })
        throw createError({ statusCode: 416, statusMessage: 'Range Not Satisfiable' })
      }
      setResponseHeaders(event, {
        'Content-Range': `bytes ${start}-${end}/${total}`,
        'Content-Length': String(end - start + 1)
      })
      event.node.res.statusCode = 206
      // h3 的 d.ts 使用 Node Readable 类型，而 Nitro 运行时实际接收 Web ReadableStream；
      // 类型定义与运行时不匹配，此处为类型断言而非行为变更。
      return sendStream(event, fs.createReadStream(filePath, { start, end }) as unknown as ReadableStream)
    }
  }

  setResponseHeaders(event, { 'Content-Length': String(total) })
  // 同 206 分支：h3 d.ts 与 Nitro 运行时的流类型不一致，属类型断言。
  return sendStream(event, fs.createReadStream(filePath) as unknown as ReadableStream)
})
