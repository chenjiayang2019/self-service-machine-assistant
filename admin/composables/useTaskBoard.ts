/**
 * 任务看板（升级 / 前端 / 系统三个页面共用）。
 *
 * 这三个页面原本各自实现了同一套东西：状态筛选 → 分页 → 点「触达/成功/失败」看设备明细 →
 * 取消进行中的任务。逻辑一模一样，只有三处不同：接口前缀、阶段/结果的展示文案、取消提示语。
 * 复制三份的结果是口子越修越不一致（例如取消任务：`system/nginx` 会检查返回 code，
 * `upgrade` 直接当成功；分页守卫有一处漏了）。统一到这里，页面只保留自己的列与操作按钮。
 */
import type { Ref } from 'vue'
import { errText } from './useApi'

export type TaskScope = 'reached' | 'success' | 'failed'
export type TaskStatus = 'all' | 'active' | 'success' | 'cancelled'

export interface TaskBoardOptions {
  /** 任务数组（页面自己 useFetch 出来，keepalive 下与页面同生命周期） */
  tasks: Ref<any[]>
  /** 重新拉取任务列表 */
  refresh: () => unknown
  /** 接口前缀，如 /api/admin/system（明细 = {base}/tasks/{id}/reports，取消 = PATCH {base}/tasks/{id}） */
  base: string
  /** 每页条数，默认 10 */
  pageSize?: number
  /** 阶段文案（升级是 install/verify，前端是 deploy/reload，系统是 command……） */
  stageLabels?: Record<string, string>
  /** 结果文案 */
  resultLabels?: Record<string, string>
  /** 取消成功提示，默认「任务 {id} 已取消」 */
  cancelMessage?: (id: string) => string
}

export function useTaskBoard(opts: TaskBoardOptions) {
  const { $api } = useNuxtApp()
  const { notify } = useToast()
  const pageSize = opts.pageSize ?? 10

  // ---------- 状态筛选 + 分页 ----------
  const taskFilter = ref<TaskStatus>('all')
  const filteredTasks = computed<any[]>(() =>
    taskFilter.value === 'all' ? opts.tasks.value : opts.tasks.value.filter((t: any) => t.status === taskFilter.value)
  )
  const taskPage = ref(1)
  const taskTotalPages = computed(() => Math.max(1, Math.ceil(filteredTasks.value.length / pageSize)))
  const pagedTasks = computed(() => {
    const start = (taskPage.value - 1) * pageSize
    return filteredTasks.value.slice(start, start + pageSize)
  })
  watch(taskFilter, () => { taskPage.value = 1 })
  // 任务被取消/新增后总数会变，当前页可能越界
  watch(opts.tasks, () => { if (taskPage.value > taskTotalPages.value) taskPage.value = taskTotalPages.value })

  // ---------- 看板数字：点开设备明细 ----------
  const detail = reactive({
    open: false,
    loading: false,
    title: '',
    filter: 'reached' as TaskScope,
    devices: [] as any[]
  })
  const detailFiltered = computed(() =>
    detail.filter === 'reached' ? detail.devices : detail.devices.filter((d: any) => d.category === detail.filter)
  )

  const stageText = (s?: string) => opts.stageLabels?.[s ?? ''] ?? (s || '-')
  const resultText = (r?: string) => opts.resultLabels?.[r ?? ''] ?? (r || '-')

  async function openDetail(task: any, scope: TaskScope) {
    const label = scope === 'reached' ? '触达' : scope === 'success' ? '成功' : '失败'
    detail.filter = scope
    detail.title = `${label}设备 · ${task.id}`
    detail.open = true
    detail.loading = true
    detail.devices = []
    try {
      const res = await $api<any>(`${opts.base}/tasks/${encodeURIComponent(task.id)}/reports`)
      if (res.code === 0) detail.devices = res.data?.devices ?? []
      else notify(res.message || '加载失败', false)
    } catch (err) {
      notify(errText(err, '加载失败'), false)
    } finally {
      detail.loading = false
    }
  }

  /** 取消任务：既接受任务对象，也接受 id 字符串 */
  async function cancelTask(task: any) {
    const id = typeof task === 'string' ? task : task?.id
    if (!id) return
    try {
      const res = await $api<any>(`${opts.base}/tasks/${id}`, { method: 'PATCH', body: { action: 'cancel' } })
      if (res.code === 0) {
        notify(opts.cancelMessage?.(id) ?? `任务 ${id} 已取消`)
        await opts.refresh()
      } else {
        notify(res.message || '取消失败', false)
      }
    } catch (err) {
      notify(errText(err, '取消失败'), false)
    }
  }

  return {
    pageSize,
    taskFilter,
    filteredTasks,
    taskPage,
    taskTotalPages,
    pagedTasks,
    detail,
    detailFiltered,
    stageText,
    resultText,
    openDetail,
    cancelTask
  }
}
