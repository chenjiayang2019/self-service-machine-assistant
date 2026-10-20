import { h } from 'vue'
import { ElMessageBox } from 'element-plus'

/**
 * 统一二次确认框（替代 window.confirm）。
 *
 * 为什么不用原生 confirm：它会阻塞渲染线程、样式与 EP 主题脱节，
 * 且在内嵌浏览器 / 无头环境下可能被直接吞掉（返回 false，操作静默不执行）。
 *
 * 多行文案用 `\n` 分隔，这里转成文本节点 + `white-space: pre-wrap` 渲染，
 * 既不引入 XSS 风险（不使用 dangerouslyUseHTMLString），又能保留换行。
 */
export const useConfirm = () => {
  async function confirm(
    message: string,
    title = '确认操作',
    opts: { type?: 'warning' | 'info' | 'error' | 'success'; confirmText?: string } = {}
  ): Promise<boolean> {
    try {
      await ElMessageBox.confirm(
        h('div', { style: 'white-space: pre-wrap; line-height: 1.65;' }, message),
        title,
        {
          type: opts.type ?? 'warning',
          confirmButtonText: opts.confirmText ?? '确定',
          cancelButtonText: '取消',
          closeOnClickModal: false,
          autofocus: false
        }
      )
      return true
    } catch {
      // 取消 / 关闭 / 按 ESC 都走到这里
      return false
    }
  }

  return { confirm }
}
