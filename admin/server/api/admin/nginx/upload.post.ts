import { createHash } from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'
import { getPackageDir, diffPackageAgainstCurrent } from '../../../utils/store'

const MAX_PACKAGE_SIZE = 512 * 1024 * 1024

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 校验 ZIP 结构：本地文件头（PK\x03\x04）与中央目录尾记录（PK\x05\x06）齐备
function looksLikeZip(buf: Buffer): boolean {
  if (buf.length < 22) return false
  const hasLocalHeader = buf[0] === 0x50 && buf[1] === 0x4b && buf[2] === 0x03 && buf[3] === 0x04
  if (!hasLocalHeader) return false
  const searchStart = Math.max(0, buf.length - 22 - 65535)
  for (let i = buf.length - 22; i >= searchStart; i--) {
    if (buf[i] === 0x50 && buf[i + 1] === 0x4b && buf[i + 2] === 0x05 && buf[i + 3] === 0x06) {
      return true
    }
  }
  return false
}

// web 前端包上传：保存并即时计算与当前线上版本的差异化预览
export default defineEventHandler(async (event) => {
  const contentLength = Number(getHeader(event, 'content-length') ?? 0)
  if (contentLength > MAX_PACKAGE_SIZE) {
    throw fail(413, '前端包超过 512 MiB 大小限制')
  }

  const parts = await readMultipartFormData(event)
  const filePart = parts?.find(p => p.name === 'file')
  if (!filePart || !filePart.data?.length) {
    throw fail(400, '缺少前端包文件（字段名 file）')
  }
  if (filePart.data.length > MAX_PACKAGE_SIZE) {
    throw fail(413, '前端包超过 512 MiB 大小限制')
  }

  const originalName = path.basename(filePart.filename ?? 'web.zip')
  const safeName = originalName.replace(/[^\w.\-]+/g, '_')
  if (!/\.zip$/i.test(safeName)) {
    throw fail(400, '前端包必须是 .zip 文件')
  }
  if (!looksLikeZip(filePart.data)) {
    throw fail(400, '前端包不是有效的 ZIP 文件')
  }

  const savedName = `${Date.now()}-${safeName}`
  const packageDir = getPackageDir()
  const savedPath = path.join(packageDir, savedName)

  fs.writeFileSync(savedPath, filePart.data)
  const sha256 = createHash('sha256').update(filePart.data).digest('hex')

  // 差异化分析：与最近一次已发布 web 版本的清单对比
  let diff = null
  try {
    const d = diffPackageAgainstCurrent(savedPath)
    diff = {
      addedCount: d.addedCount,
      changedCount: d.changedCount,
      removedCount: d.removedCount,
      currentVersion: d.currentVersion,
      // 仅回传前 200 条明细，避免大包响应过大
      added: d.added.slice(0, 200),
      changed: d.changed.slice(0, 200),
      removed: d.removed.slice(0, 200)
    }
  } catch (err) {
    // 清单计算失败不阻断上传，交由发布时再校验
    console.warn('[nginx-upload] 差异化分析失败：', (err as Error).message)
  }

  return {
    code: 0,
    data: {
      packageUrl: `/packages/${savedName}`,
      originalName,
      size: filePart.data.length,
      sha256,
      diff
    }
  }
})
