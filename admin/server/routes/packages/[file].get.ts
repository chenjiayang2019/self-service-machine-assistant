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

  setHeader(event, 'Accept-Ranges', 'bytes')
  setHeader(event, 'Content-Type', 'application/zip')
  setHeader(event, 'Content-Disposition', `attachment; filename="${name}"`)

  if (rangeHeader) {
    const match = /bytes=(\d*)-(\d*)/.exec(rangeHeader)
    if (match) {
      const start = match[1] ? parseInt(match[1], 10) : 0
      const end = match[2] ? Math.min(parseInt(match[2], 10), total - 1) : total - 1
      if (start >= total || start > end) {
        setHeader(event, 'Content-Range', `bytes */${total}`)
        throw createError({ statusCode: 416, statusMessage: 'Range Not Satisfiable' })
      }
      setHeader(event, 'Content-Range', `bytes ${start}-${end}/${total}`)
      setHeader(event, 'Content-Length', String(end - start + 1))
      event.node.res.statusCode = 206
      return sendStream(event, fs.createReadStream(filePath, { start, end }))
    }
  }

  setHeader(event, 'Content-Length', String(total))
  return sendStream(event, fs.createReadStream(filePath))
})
