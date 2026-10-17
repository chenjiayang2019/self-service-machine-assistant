import { listAdminOperationActions, listAdminOperationLogs } from '../../../utils/store'

// 后台操作日志：分页查询 + 动作类型清单（供筛选下拉）
// - 仅返回审计字段，不含任何请求体（避免把敏感参数带出）
export default defineEventHandler((event) => {
  const query = getQuery(event)
  const data = listAdminOperationLogs({
    page: Number(query.page ?? 1),
    pageSize: Number(query.pageSize ?? 20),
    action: query.action ? String(query.action) : '',
    ok: query.ok === undefined ? '' : String(query.ok),
    keyword: query.keyword ? String(query.keyword) : ''
  })

  return { code: 0, data: { ...data, actions: listAdminOperationActions() } }
})
