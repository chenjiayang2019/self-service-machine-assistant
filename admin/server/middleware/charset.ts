/**
 * 统一接口响应编码：为 JSON 响应补上 charset=utf-8。
 *
 * 背景：部分非浏览器客户端（终端上报校验、curl、脚本）在 content-type 缺少 charset 时，
 * 会按 Latin-1 解码响应体，导致中文（设备名/日志/消息）显示为乱码。
 * h3 默认输出 `application/json`（不带 charset），此处在响应头写入前统一补全。
 */
export default defineEventHandler((event) => {
    const res = event.node?.res
    if (!res) return

    const originalSetHeader = res.setHeader.bind(res)
    res.setHeader = function (name: string | number, value: number | string | readonly string[]) {
        if (
            String(name).toLowerCase() === 'content-type' &&
            typeof value === 'string' &&
            /^application\/json\b/i.test(value) &&
            !/charset/i.test(value)
        ) {
            return originalSetHeader(String(name), `${value}; charset=utf-8`)
        }
        return originalSetHeader(String(name), value)
    } as typeof res.setHeader
})
