import { createHash } from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'
import { getPackageDir } from '../../../utils/store'

const MAX_PACKAGE_SIZE = 512 * 1024 * 1024

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 校验 ZIP 结构：本地文件头（PK\x03\x04）与中央目录尾记录（PK\x05\x06）齐备
function looksLikeZip(buf: Buffer): boolean {
  if (buf.length < 22) return false
  const hasLocalHeader = buf[0] === 0x50 && buf[1] === 0x4b && buf[2] === 0x03 && buf[3] === 0x04
  if (!hasLocalHeader) return false
  // EOCD 位于文件末尾（最多 65557 字节注释），逆向查找签名
  const searchStart = Math.max(0, buf.length - 22 - 65535)
  for (let i = buf.length - 22; i >= searchStart; i--) {
    if (buf[i] === 0x50 && buf[i + 1] === 0x4b && buf[i + 2] === 0x05 && buf[i + 3] === 0x06) {
      return true
    }
  }
  return false
}

// 升级包上传：限制包类型/大小，保存文件并计算 SHA-256
export default defineEventHandler(async (event) => {
  const contentLength = Number(getHeader(event, 'content-length') ?? 0)
  if (contentLength > MAX_PACKAGE_SIZE) {
    throw fail(413, '升级包超过 512 MiB 大小限制')
  }

  const parts = await readMultipartFormData(event)
  const filePart = parts?.find(p => p.name === 'file')
  if (!filePart || !filePart.data?.length) {
    throw fail(400, '缺少升级包文件（字段名 file）')
  }
  if (filePart.data.length > MAX_PACKAGE_SIZE) {
    throw fail(413, '升级包超过 512 MiB 大小限制')
  }

  const originalName = path.basename(filePart.filename ?? 'package.zip')
  const safeName = originalName.replace(/[^\w.\-]+/g, '_')
  if (!/\.zip$/i.test(safeName)) {
    throw fail(400, '升级包必须是 .zip 文件')
  }
  if (!looksLikeZip(filePart.data)) {
    throw fail(400, '升级包不是有效的 ZIP 文件')
  }

  const savedName = `${Date.now()}-${safeName}`
  const packageDir = getPackageDir()
  const savedPath = path.join(packageDir, savedName)

  fs.writeFileSync(savedPath, filePart.data)
  const sha256 = createHash('sha256').update(filePart.data).digest('hex')

  return {
    code: 0,
    data: {
      packageUrl: `/packages/${savedName}`,
      originalName,
      size: filePart.data.length,
      sha256
    }
  }
})
