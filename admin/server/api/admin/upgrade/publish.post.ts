import { compareSemver, createTask, type UpgradeTask } from '../../../utils/store'

// 发布升级任务：版本号 / 升级范围 / 升级时间窗
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  const version = String(body?.version ?? '').trim()
  const packageUrl = String(body?.packageUrl ?? '').trim()

  if (!/^\d+\.\d+\.\d+/.test(version)) {
    return { code: 400, message: 'version 需为语义化版本号（如 2.1.0）' }
  }
  if (!packageUrl) {
    return { code: 400, message: 'packageUrl 不能为空（可先上传升级包）' }
  }

  if (compareSemver(version, '0.0.0') === 0) {
    return { code: 400, message: 'version 无效' }
  }

  const scopeType = ['all', 'deviceIds', 'groups'].includes(body?.scopeType) ? body.scopeType : 'all'
  const task: UpgradeTask = {
    id: `UP${Date.now().toString().slice(-8)}${Math.floor(Math.random() * 90 + 10)}`,
    version,
    packageUrl,
    sha256: body?.sha256 ? String(body.sha256).toLowerCase() : undefined,
    size: body?.size ? Number(body.size) : undefined,
    scope: {
      type: scopeType,
      deviceIds: Array.isArray(body?.deviceIds) ? body.deviceIds.map(String) : undefined,
      groups: Array.isArray(body?.groups) ? body.groups.map(String) : undefined,
      minCurrentVersion: body?.minCurrentVersion ? String(body.minCurrentVersion) : undefined
    },
    window: (body?.windowStart || body?.windowEnd)
      ? { start: body?.windowStart || undefined, end: body?.windowEnd || undefined }
      : undefined,
    forceUpgrade: !!body?.forceUpgrade,
    releaseNote: body?.releaseNote ? String(body.releaseNote) : undefined,
    status: 'active',
    createdAt: new Date().toISOString()
  }

  createTask(task)
  return { code: 0, data: task }
})
