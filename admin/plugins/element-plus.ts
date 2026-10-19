// 样式在插件里 import（打包器一定会处理；nuxt.config 的 css 数组曾未解析到包内路径，导致组件无样式）
import 'element-plus/dist/index.css'
import '../assets/css/element-theme.css'

import ElementPlus from 'element-plus'
import zhCn from 'element-plus/es/locale/lang/zh-cn'

// Element Plus 全量注册（后台管理系统，组件用得全，体积不敏感）。
// 主题色/圆角/字号在 assets/css/element-theme.css 里与现有设计系统对齐。
export default defineNuxtPlugin((nuxtApp) => {
  nuxtApp.vueApp.use(ElementPlus, { locale: zhCn })
})