import { recordAdminOperation } from '../utils/store'

/**
 * 后台操作审计中间件：把所有「写操作」（POST/PUT/PATCH/DELETE）登记到 admin_op_logs。
 *
 * 设计要点：
 * - **只登记、不影响业务**：写在响应 finish 之后，异常一律吞掉；
 * - **跳过 /api/admin/oplog 自身**，避免自记录与递归；
 * - 鉴权失败（401）由 admin-auth 中间件单独登记（本中间件按文件名排序运行在其**之后**，捕获不到抛错请求）；
 * - 不读取请求体（会消费流导致业务读到空 body），因此摘要取自「路由 → 动作名」映射与 URL 中的目标 ID。
 */

const MUTATING = new Set(['POST', 'PUT', 'PATCH', 'DELETE'])

const ROUTES: Array<{ re: RegExp, action: string, target?: (m: RegExpMatchArray) => string }> = [
  // 终端配置
  { re: /^\/api\/admin\/config\/batch$/, action: '终端配置·总的下发' },
  { re: /^\/api\/admin\/config\/set$/, action: '终端配置·单项下发' },
  { re: /^\/api\/admin\/config\/delete$/, action: '终端配置·删除下发项' },
  // 程序管理（升级）
  { re: /^\/api\/admin\/upgrade\/upload$/, action: '程序管理·上传升级包' },
  { re: /^\/api\/admin\/upgrade\/publish$/, action: '程序管理·发布升级' },
  { re: /^\/api\/admin\/upgrade\/tasks\/([^/]+)$/, action: '程序管理·取消升级任务', target: m => m[1] },
  // 前端管理（内置 HTTP 前端服务）
  { re: /^\/api\/admin\/nginx\/upload$/, action: '前端管理·上传前端包' },
  { re: /^\/api\/admin\/nginx\/publish-web$/, action: '前端管理·发布前端包' },
  { re: /^\/api\/admin\/nginx\/publish-config$/, action: '前端管理·下发前端配置' },
  { re: /^\/api\/admin\/nginx\/publish-command$/, action: '前端管理·下发服务命令' },
  { re: /^\/api\/admin\/nginx\/tasks\/([^/]+)$/, action: '前端管理·取消任务', target: m => m[1] },
  // 系统管理
  { re: /^\/api\/admin\/system\/publish-command$/, action: '系统管理·下发系统命令' },
  { re: /^\/api\/admin\/system\/tasks\/([^/]+)$/, action: '系统管理·取消任务', target: m => m[1] },
  // 设备台账
  { re: /^\/api\/admin\/devices\/bulk-group$/, action: '设备台账·批量设置分组' },
  { re: /^\/api\/admin\/devices\/([^/]+)$/, action: '设备台账·更新设备', target: m => decodeURIComponent(m[1]) }
]

function describe(method: string, path: string): { action: string, target: string } {
  for (const r of ROUTES) {
    const m = path.match(r.re)
    if (m) return { action: r.action, target: r.target ? r.target(m) : '' }
  }
  return { action: `${method} ${path}`, target: '' }
}

export default defineEventHandler((event) => {
  const path = event.path
  if (!path.startsWith('/api/admin/')) return
  if (path.startsWith('/api/admin/oplog')) return
  // 初始化动作由接口自己写带细节的审计（模式 / 文件名 / 体积），这里跳过避免重复记录
  if (path.startsWith('/api/admin/setup/')) return

  const method = String(event.method ?? '').toUpperCase()
  if (!MUTATING.has(method)) return

  const started = Date.now()
  const { action, target } = describe(method, path)
  const forwarded = String(getHeader(event, 'x-forwarded-for') ?? '').split(',')[0].trim()
  const ip = forwarded || event.node.req.socket?.remoteAddress || ''

  // 响应结束后登记（不阻塞响应、失败静默）
  event.node.res.on('finish', () => {
    const statusCode = event.node.res.statusCode || 0
    recordAdminOperation({
      method,
      path,
      action,
      target,
      summary: statusCode >= 400 ? `HTTP ${statusCode}` : '',
      // 操作者归因：admin-auth 已把身份挂到 context（master-key / 账号用户名 / readonly-token）
      actor: (event.context as any)?.__adminIdentity?.actor ?? '',
      ok: statusCode < 400,
      statusCode,
      ip,
      durationMs: Date.now() - started
    })
  })
})
