// 终端连通性探测（自助机"一键连通性验证"调用此接口）
export default defineEventHandler(() => {
  return { code: 0, status: 'ok', ts: new Date().toISOString() }
})
