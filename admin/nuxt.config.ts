export default defineNuxtConfig({
  compatibilityDate: '2025-07-15',
  devtools: { enabled: false },
  // main.css 先加载（含现有 CSS 变量），element-theme.css 最后加载用于覆盖 Element Plus 主题
  css: [
    '~/assets/css/main.css',
    'element-plus/dist/index.css',
    '~/assets/css/element-theme.css'
  ],
  build: {
    transpile: ['element-plus']
  },
  app: {
    head: {
      title: '自助机后台管理系统',
      htmlAttrs: { lang: 'zh-CN' }
    }
  }
})
