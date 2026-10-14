/**
 * 管理端 API 客户端插件：
 * - 从 cookie 读取管理令牌，为 /api/admin/* 请求自动注入 Authorization: Bearer <token>
 * - 收到 401 时清令牌并跳转登录页
 */

const TOKEN_COOKIE = 'adminToken'

export default defineNuxtPlugin(() => {
    const config = useRuntimeConfig()

    const api = $fetch.create({
        onRequest({ request, options }) {
            const token = useCookie(TOKEN_COOKIE).value
            if (token && String(request).startsWith('/api/admin/')) {
                // ofetch 的 headers 类型为 Web Headers，直接构造新 Headers 注入
                const headers = new Headers(options.headers as HeadersInit)
                headers.set('Authorization', `Bearer ${token}`)
                options.headers = headers
            }
        },
        async onResponseError({ response }) {
            if (response?.status === 401 && import.meta.client) {
                useCookie(TOKEN_COOKIE).value = null
                const current = window.location.pathname + window.location.search
                if (!current.startsWith('/login')) {
                    await navigateTo(`/login?redirect=${encodeURIComponent(current)}`)
                }
            }
        }
    })

    return {
        provide: { api }
    }
})
