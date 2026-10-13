export default defineNuxtConfig({
  compatibilityDate: '2025-07-15',
  devtools: { enabled: false },
  css: ['~/assets/css/main.css'],
  app: {
    head: {
      title: '自助机后台管理系统',
      htmlAttrs: { lang: 'zh-CN' }
    }
  }
})
