/**
 * 最近 N 次初始化自检（默认 10，最多 50）。
 * 页面展示「最近自检」用：只看最后一次无法判断「一直稳定绿」还是「刚变绿」。
 */
import { listSelfChecks } from '../../../utils/store-selfcheck'

export default defineEventHandler((event) => {
    const q = getQuery(event)
    return { code: 0, data: { items: listSelfChecks(Number(q.limit ?? 10)) } }
})
