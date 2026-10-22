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

/**
 * 二次令牌输入框（用于关机 / 系统重启这类不可逆操作）。
 *
 * 与 confirm 分开的原因：这里要拿到用户输入的内容而不只是 true/false。
 * 返回 null 表示用户取消；返回字符串表示输入了（是否真的正确由**服务端**校验，
 * 前端校验只负责挡住空值，别在这里假装自己做安全）。
 */
export const useConfirmToken = () => {
  async function promptToken(
    message: string,
    title = '二次验证'
  ): Promise<string | null> {
    try {
      const { value } = await ElMessageBox.prompt(
        h('div', { style: 'white-space: pre-wrap; line-height: 1.65;' }, message),
        title,
        {
          type: 'warning',
          inputType: 'password',
          inputPlaceholder: '请输入管理令牌',
          confirmButtonText: '验证并下发',
          cancelButtonText: '取消',
          closeOnClickModal: false,
          closeOnPressEscape: true,
          inputValidator: (v: string) => (v && v.trim() ? true : '请输入管理令牌')
        }
      )
      return (value ?? '').trim() || null
    } catch {
      // 取消 / 关闭 / ESC
      return null
    }
  }

  return { promptToken }
}
