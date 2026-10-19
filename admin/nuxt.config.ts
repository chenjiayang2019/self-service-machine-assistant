export default defineNuxtConfig({
  compatibilityDate: '2025-07-15',
  devtools: { enabled: false },
  // Element Plus 与主题覆盖在 plugins/element-plus.ts 里 import（见该文件注释）
  css: ['~/assets/css/main.css'],
  app: {
    head: {
      title: '自助机后台管理系统',
      htmlAttrs: { lang: 'zh-CN' }
    }
  }
})
