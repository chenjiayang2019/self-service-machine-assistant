import {
  compareSemver,
  computePackageManifest,
  createNginxTask,
  getNginxCurrentWebVersion,
  isValidSemver,
  resolvePackagePath,
  saveNginxManifest,
  type NginxTask
} from '../../../utils/store'

function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}

// 发布 web 升级任务：记录前端包清单（供下次差异化分析基准），创建 web 类型任务
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  const version = String(body?.version ?? '').trim()
  const packageUrl = String(body?.packageUrl ?? '').trim()

  if (!isValidSemver(version)) {
    throw fail(400, 'version 需为有效的语义化版本号（如 1.2.0）')
  }
  if (!packageUrl) {
    throw fail(400, 'packageUrl 不能为空（请先上传前端包）')
  }

  const currentVersion = getNginxCurrentWebVersion()
  if (currentVersion && Number.isFinite(compareSemver(version, currentVersion))) {
    if (compareSemver(version, currentVersion) <= 0) {
      throw fail(400, `version 必须高于当前线上版本 ${currentVersion}`)
    }
  }

  const scopeType = ['all', 'deviceIds', 'groups'].includes(body?.scopeType) ? body.scopeType : 'all'
  const deviceIds = Array.isArray(body?.deviceIds) ? body.deviceIds.map(String).filter(Boolean) : []
  const groups = Array.isArray(body?.groups) ? body.groups.map(String).filter(Boolean) : []
  if (scopeType === 'deviceIds' && deviceIds.length === 0) {
    throw fail(400, '指定终端范围需要提供 deviceIds')
  }
  if (scopeType === 'groups' && groups.length === 0) {
    throw fail(400, '分组范围需要提供 groups')
  }

  const sha256 = body?.sha256 ? String(body.sha256).toLowerCase().trim() : undefined
  if (sha256 && !/^[a-f0-9]{64}$/.test(sha256)) {
    throw fail(400, 'sha256 需为 64 位十六进制字符串')
  }

  // 计算并保存该版本的逐文件清单（差异化基准）
  const localPath = resolvePackagePath(packageUrl)
  if (localPath) {
    try {
      saveNginxManifest(version, computePackageManifest(localPath))
    } catch (err) {
      throw fail(400, `前端包清单解析失败：${(err as Error).message}`)
    }
  }

  const task: NginxTask = {
    id: `NGW${Date.now().toString().slice(-8)}${Math.floor(Math.random() * 90 + 10)}`,
    type: 'web',
    version,
    packageUrl,
    sha256,
    size: body?.size ? Number(body.size) : undefined,
    scope: {
      type: scopeType,
      deviceIds: scopeType === 'deviceIds' ? deviceIds : undefined,
      groups: scopeType === 'groups' ? groups : undefined
    },
    force: !!body?.force,
    status: 'active',
    createdAt: new Date().toISOString()
  }

  createNginxTask(task)
  return { code: 0, data: task }
})
