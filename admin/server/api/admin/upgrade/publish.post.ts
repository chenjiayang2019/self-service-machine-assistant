import { fail } from '../../../utils/http-error'
import { parseTaskScopeType } from '../../../utils/task-scope'
import { compareSemver, createTask, isValidSemver, type UpgradeTask } from '../../../utils/store'

// 发布升级任务：版本号 / 升级范围 / 升级时间窗
export default defineEventHandler(async (event) => {
  const body = await readBody<Record<string, any>>(event)
  const version = String(body?.version ?? '').trim()
  const packageUrl = String(body?.packageUrl ?? '').trim()

  if (!isValidSemver(version)) {
    throw fail(400, 'version 需为有效的语义化版本号（如 2.1.0）')
  }
  if (!packageUrl) {
    throw fail(400, 'packageUrl 不能为空（可先上传升级包）')
  }

  if (compareSemver(version, '0.0.0') <= 0) {
    throw fail(400, 'version 必须大于 0.0.0')
  }

  const minCurrentVersion = body?.minCurrentVersion ? String(body.minCurrentVersion).trim() : undefined
  if (minCurrentVersion && !isValidSemver(minCurrentVersion)) {
    throw fail(400, 'minCurrentVersion 需为有效的语义化版本号')
  }
  const sha256 = body?.sha256 ? String(body.sha256).toLowerCase().trim() : undefined
  if (sha256 && !/^[a-f0-9]{64}$/.test(sha256)) {
    throw fail(400, 'sha256 需为 64 位十六进制字符串')
  }

  // scopeType 必填且只能是 all/deviceIds/groups：拼错不再静默按「全部终端」下发（见 utils/task-scope.ts）
  const scopeType = parseTaskScopeType(body?.scopeType)
  const deviceIds = Array.isArray(body?.deviceIds) ? body.deviceIds.map(String).filter(Boolean) : []
  const groups = Array.isArray(body?.groups) ? body.groups.map(String).filter(Boolean) : []
  if (scopeType === 'deviceIds' && deviceIds.length === 0) {
    throw fail(400, '指定终端范围需要提供 deviceIds')
  }
  if (scopeType === 'groups' && groups.length === 0) {
    throw fail(400, '分组范围需要提供 groups')
  }
  if (body?.windowStart && Number.isNaN(Date.parse(body.windowStart))) {
    throw fail(400, 'windowStart 不是有效的时间')
  }
  if (body?.windowEnd && Number.isNaN(Date.parse(body.windowEnd))) {
    throw fail(400, 'windowEnd 不是有效的时间')
  }

  // 实测坑：既没时间窗、也没勾「紧急强更」时，终端侧 `Window?.Contains(now) ?? false` 恒为 false，
  // 任务会永远停在"等待升级时间窗口"且页面只显示 active ⇒ 在这里直接拦掉，别让它变成僵尸任务。
  if (!body?.forceUpgrade && !body?.windowStart && !body?.windowEnd) {
    throw fail(400, '请填写升级时间窗（windowStart/windowEnd），或勾选「紧急强更（forceUpgrade）」；两者都不填时终端会一直等待时间窗而永不升级')
  }

  const task: UpgradeTask = {
    id: `UP${Date.now().toString().slice(-8)}${Math.floor(Math.random() * 90 + 10)}`,
    version,
    packageUrl,
    sha256,
    size: body?.size ? Number(body.size) : undefined,
    scope: {
      type: scopeType,
      deviceIds: scopeType === 'deviceIds' ? deviceIds : undefined,
      groups: scopeType === 'groups' ? groups : undefined,
      minCurrentVersion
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
