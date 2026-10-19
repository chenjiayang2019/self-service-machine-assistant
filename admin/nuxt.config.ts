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
  },
  // Element Plus 必须 inline：Nitro 默认把依赖外部化，运行时 ESM 产物 import '@popperjs/core'
  // 的具名导出会失败（"Named export 'placements' not found / CommonJS module"），整站 500。
  nitro: {
    externals: {
      inline: ['element-plus', '@popperjs/core']
    }
  }
})
