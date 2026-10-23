import { errText } from './useApi'

export type PublishScopeType = 'deviceIds' | 'groups' | 'all'

export interface PublishFormOptions {
  /** 初始范围类型（页面模板里的单选按钮仍是各页自己写的，这里只定初值） */
  defaultScope?: PublishScopeType
  /** 页面自己的业务字段（version / action / window…），合并进同一个 form 便于模板绑定 */
  extra?: Record<string, any>
}

/**
 * 发布/下发页共用的「范围选择 + 发布请求」逻辑。
 *
 * 三个发布二级页（upgrade/nginx/system）原本各写一份：设备与分组两个下拉的数据源、
 * scope 三态切换与必选校验、payload 组装、发布请求的 code 检查 / 成功提示 / 跳转 / 错误文案。
 * scopeType 拼写、deviceIds 漏带这类事故只需要修一处（发布页曾经就是重灾区）。
 *
 * 用法（页面 setup 顶层 await）：
 *   const { form, devices, groupNames, scopeReady, applyScope, send, busy }
 *     = await usePublishForm({ defaultScope: 'all' })
 */
export async function usePublishForm(opts: PublishFormOptions = {}) {
  const api = (useNuxtApp() as any).$api as any
  const { notify } = useToast()

  const form = reactive(Object.assign(
    {
      scopeType: (opts.defaultScope ?? 'deviceIds') as PublishScopeType,
      deviceIds: [] as string[],
      groups: [] as string[]
    },
    opts.extra ?? {}
  ))

  const { data: devicesData } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: api })
  const { data: groupNamesData } = await useFetch<any>('/api/admin/devices/groups', { default: () => null, $fetch: api })

  const devices = computed<any[]>(() => devicesData.value?.data?.devices ?? [])
  const groupNames = computed<string[]>(() => groupNamesData.value?.data ?? [])

  /** 范围是否选够：全部终端恒过；指定设备/分组至少选一个 */
  const scopeReady = computed(() => {
    if (form.scopeType === 'all') return true
    if (form.scopeType === 'deviceIds') return form.deviceIds.length > 0
    return form.groups.length > 0
  })

  /** 把 scope 字段合并进 payload（deviceIds / groups 只在对应范围下带出）；extra 字段不属于 scope */
  function applyScope(payload: Record<string, any>) {
    payload.scopeType = form.scopeType
    if (form.scopeType === 'deviceIds') payload.deviceIds = [...form.deviceIds]
    if (form.scopeType === 'groups') payload.groups = [...form.groups]
  }

  const busy = ref(false)

  /**
   * 发起发布/下发请求：统一处理 busy、业务 code 检查、成功提示（{id} 会替换成任务号）与跳转、错误文案。
   * payload 里除 scope 外的业务字段由页面自己组装。
   */
  async function send(
    payload: Record<string, any>,
    cfg: {
      url: string
      headers?: Record<string, string>
      successText: string
      redirect: string
      fallbackError?: string
    }
  ): Promise<boolean> {
    busy.value = true
    try {
      const r: any = await api(cfg.url, { method: 'POST', body: payload, headers: cfg.headers })
      if (r.code !== 0) throw new Error(r.message || cfg.fallbackError || '发布失败')
      notify(cfg.successText.replace('{id}', r?.data?.id ?? ''))
      await navigateTo(cfg.redirect)
      return true
    } catch (e: any) {
      notify(errText(e, cfg.fallbackError ?? '发布失败'), false)
      return false
    } finally {
      busy.value = false
    }
  }

  return { form, devices, groupNames, scopeReady, applyScope, send, busy }
}
