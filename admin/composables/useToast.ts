import { ElMessage } from 'element-plus'

/**
 * 统一的操作反馈提示。
 *
 * 历史坑：早期各页面在模板底部渲染 `<AppToast>` 组件，Element Plus 迁移时该标签被删掉，
 * 但脚本里的 `notify()` 调用（全站 100+ 处）全部保留 ⇒ 12 个页面的成功/失败提示静默丢失：
 * 用户点「发布 / 下发」后看不到任何反馈，失败也无从得知。
 *
 * 现在统一走 Element Plus 的 ElMessage：挂在 body 上，任何页面、任何弹窗内都能显示，
 * 不再依赖「每页记得渲染一个组件」这种容易漏的约束。
 */
export const useToast = () => {
  function notify(text: string, ok = true) {
    // notify('') 的历史语义是「清掉上一条提示」（各操作开始前调用）
    if (!text) {
      ElMessage.closeAll()
      return
    }
    ElMessage({
      message: text,
      type: ok ? 'success' : 'error',
      duration: 4000,
      showClose: true,
      // 相同文案合并显示，避免轮询 / 连点刷屏
      grouping: true
    })
  }

  return { notify }
}
