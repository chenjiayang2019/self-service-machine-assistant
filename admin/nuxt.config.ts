export default defineNuxtConfig({
  compatibilityDate: '2025-07-15',
  devtools: { enabled: false },
  // 关闭 SSR：这是内网运维台，没有 SEO / 首屏要求，SSR 带来的只有代价 ——
  //   1) Element Plus 的下拉/弹窗/空图在 SSR 下必然产生 hydration mismatch
  //      （el-empty 的 SVG mask 用生成 id、el-dialog 的遮罩 z-index 用全局自增计数器、
  //        el-select 的 popper 内容只在客户端渲染），逐处包 ClientOnly 不可持续；
  //   2) SSR-only 事故已经踩过两次：新页面拿不到 $api 自动导入导致整页 500、
  //      element-plus 被 Nitro 外部化导致具名导出失败。
  // 关掉后：页面在客户端渲染，EP 行为可预期，hydrate 警告归零。
  // 若要恢复 SSR，删掉这行并重新排查上述三类组件。
  ssr: false,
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
  // 注意：externals 是 Nitro 真实支持的配置，但 Nuxt 的 resolved 配置类型
  // （ResolveNuxtNitroConfig<NitroConfigFallback>）漏掉了它，tsc 会误报
  // "does not exist in type ... NitroConfigFallback"。运行时由 Nitro 直接读取，不受影响。
  // 故对 nitro 整块做 as any 以绕开这条类型包装缺漏；externals.inline 仍是真实生效配置。
  nitro: {
    externals: {
      inline: ['element-plus', '@popperjs/core']
    }
  } as Record<string, unknown>,
})
