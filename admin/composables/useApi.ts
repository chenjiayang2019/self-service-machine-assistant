/**
 * 接口层的小工具。
 *
 * `errText` 原本在 9 个页面里各写一遍（还有几处内联成 `err?.data?.message ?? err?.message ?? '…'`），
 * 口径其实完全一样：Nuxt/ofetch 把后端 `{ code, message }` 塞在 `err.data` 里，
 * 网络层异常只有 `err.message`。统一到这里，改文案优先级时只改一处。
 */
export function errText(err: unknown, fallback = '操作失败'): string {
  const e = err as any
  // 两种后端形状都见过：{ message } 直接给，或包一层 { data: { message } }
  // （groups / nginx-config 两个页面原来各写了一份更宽的版本，其余页面只认第一种，
  //   同一个错误在不同页面上文案会不一样，这里统一按最宽的取）
  for (const v of [e?.data?.message, e?.data?.data?.message, e?.message]) {
    if (typeof v === 'string' && v) return v
  }
  return fallback
}
