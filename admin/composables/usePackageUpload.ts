import { errText } from './useApi'

export interface PackageInfo {
  name: string
  packageUrl: string
  sha256: string
  size: number
}

export interface PackageUploadHooks {
  /** 上传成功后回调（前端网页包会带 diff 统计：addedCount/changedCount/removedCount） */
  onDone?: (data: any) => void
  /** 「重新选择」清空包信息时回调（页面顺带清自己的派生状态，如 diff） */
  onReset?: () => void
  /** 上传成功提示，默认「文件已上传」 */
  toast?: string
}

/**
 * 发布页的包上传（升级包 / 前端网页包共用）。
 * 服务端校验 ZIP 结构并计算 SHA-256，返回 packageUrl + sha256 + size；
 * 与 el-upload 的 http-request 直接对接：:http-request="doUpload"。
 */
export function usePackageUpload(endpoint: string, hooks: PackageUploadHooks = {}) {
  const api = (useNuxtApp() as any).$api as any
  const { notify } = useToast()

  const pkg = ref<PackageInfo | null>(null)
  const uploading = ref(false)

  async function doUpload(opt: any) {
    const file = opt?.file
    if (!file) return
    uploading.value = true
    try {
      const fd = new FormData()
      fd.append('file', file, file.name)
      const r: any = await api(endpoint, { method: 'POST', body: fd })
      const d = r?.data ?? r
      pkg.value = { name: file.name, packageUrl: d.packageUrl, sha256: d.sha256, size: d.size ?? file.size }
      hooks.onDone?.(d)
      notify(hooks.toast ?? '文件已上传')
    } catch (e: any) {
      notify(errText(e, '上传失败'), false)
    } finally {
      uploading.value = false
    }
  }

  function resetPkg() {
    pkg.value = null
    hooks.onReset?.()
  }

  return { pkg, uploading, doUpload, resetPkg }
}
