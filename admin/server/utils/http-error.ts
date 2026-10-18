/**
 * 统一的接口错误构造。
 *
 * 原先 15 个接口文件各自复制了同一份 `fail()`（共 73 处调用）——
 * 想调整错误体格式（比如加 traceId、换 code 语义）要改 15 遍，必然改漏。
 *
 * 约定：业务错误用 4xx + 明确 message；响应体形状 `{ code, message }` 由 Nitro 的
 * error.data 带出，前端 `apiFetch` 统一读取。
 *
 * 注意：`server/api/admin/logs/task.get.ts` 仍是**另一套老约定**
 * （HTTP 200 + `{ code }` 业务码，前端轮询直接读 `res.code`）。
 * 本文件不覆盖它 —— 要统一必须先改前端轮询逻辑，别只改服务端。
 */
export function fail(statusCode: number, message: string) {
  return createError({ statusCode, statusMessage: message, data: { code: statusCode, message } })
}
