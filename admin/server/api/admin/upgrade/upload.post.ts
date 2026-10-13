import { createHash } from 'node:crypto'
import fs from 'node:fs'
import path from 'node:path'
import { getPackageDir } from '../../../utils/store'

// 升级包上传：保存文件并计算 SHA-256 / 大小，返回包下载地址
export default defineEventHandler(async (event) => {
  const parts = await readMultipartFormData(event)
  const filePart = parts?.find(p => p.name === 'file')
  if (!filePart || !filePart.data?.length) {
    return { code: 400, message: '缺少升级包文件（字段名 file）' }
  }

  const originalName = path.basename(filePart.filename ?? 'package.zip')
  const safeName = originalName.replace(/[^\w.\-]+/g, '_')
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
