/**
 * 统一的操作反馈提示：4 秒后自动消失。
 * 各页面共用一个 toast 实例，避免每个页面各写一套 reactive + 样式。
 */
export const useToast = () => {
  const toast = reactive({ text: '', ok: true })
  let timer: ReturnType<typeof setTimeout> | null = null

  function notify(text: string, ok = true) {
    if (timer) {
      clearTimeout(timer)
      timer = null
    }
    toast.text = text ?? ''
    toast.ok = ok
    if (toast.text) {
      timer = setTimeout(() => {
        toast.text = ''
        timer = null
      }, 4000)
    }
  }

  return { toast, notify }
}
