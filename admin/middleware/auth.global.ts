/**
 * 全局路由守卫：未携带管理令牌时跳转登录页；
 * 已登录时访问 /login 直接回首页。登录页本身（layout: false）不受布局影响。
 */
export default defineNuxtRouteMiddleware((to) => {
    const token = useCookie('adminToken').value

    if (!token && to.path !== '/login') {
        return navigateTo(`/login?redirect=${encodeURIComponent(to.fullPath)}`)
    }
    if (token && to.path === '/login') {
        return navigateTo('/')
    }
})
