<script setup lang="ts">
definePageMeta({ keepalive: true , help: '发布升级包（版本号 / 升级范围 / 升级时间），并跟踪各终端执行结果。'})
import { fmtTime } from '~/composables/useFormat'

useHead({ title: '程序管理 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { toast, notify } = useToast()
const { data: tasksData, refresh: refreshTasks } = await useFetch<any>('/api/admin/upgrade/tasks', { default: () => null, $fetch: $api })
const { data: groupsData } = await useFetch<any>('/api/admin/devices/groups', { default: () => null, $fetch: $api })
const existingGroups = computed(() => groupsData.value?.data ?? [])

const form = reactive({
  version: '',
  packageUrl: '',
  sha256: '',
  size: 0,
  scopeType: 'all',
  deviceIds: '',
  groups: '',
  minCurrentVersion: '',
  windowStart: '',
  windowEnd: '',
  forceUpgrade: false,
  releaseNote: ''
})

const uploading = ref(false)
const publishing = ref(false)

async function onUploadFile(e: Event) {
  const input = e.target as HTMLInputElement
  const file = input.files?.[0]
  if (!file) return
  uploading.value = true
  notify('')
  try {
    const fd = new FormData()
    fd.append('file', file)
    const res = await $api<any>('/api/admin/upgrade/upload', { method: 'POST', body: fd })
    if (res.code === 0) {
      form.packageUrl = res.data.packageUrl
      form.sha256 = res.data.sha256
      form.size = res.data.size
      notify(`升级包已上传：${res.data.originalName}`)
    } else {
      notify(res.message || '上传失败', false)
    }
  } catch (err: any) {
    // createError 走 HTTP 错误码时 $fetch 抛错，message 在 data 中
    notify(err?.data?.message ?? err?.message ?? '上传失败', false)
  } finally {
    uploading.value = false
    input.value = ''
  }
}

async function publish() {
  publishing.value = true
  notify('')
  try {
    const res = await $api<any>('/api/admin/upgrade/publish', {
      method: 'POST',
      body: {
        version: form.version,
        packageUrl: form.packageUrl,
        sha256: form.sha256,
        size: form.size,
        scopeType: form.scopeType,
        deviceIds: form.scopeType === 'deviceIds'
          ? form.deviceIds.split(/[\s,;，；]+/).filter(Boolean) : undefined,
        groups: form.scopeType === 'groups'
          ? form.groups.split(/[\s,;，；]+/).filter(Boolean) : undefined,
        minCurrentVersion: form.minCurrentVersion || undefined,
        windowStart: form.windowStart ? new Date(form.windowStart).toISOString() : undefined,
        windowEnd: form.windowEnd ? new Date(form.windowEnd).toISOString() : undefined,
        forceUpgrade: form.forceUpgrade,
        releaseNote: form.releaseNote || undefined
      }
    })
    if (res.code === 0) {
      notify(`任务 ${res.data.id} 发布成功`)
      form.version = ''; form.packageUrl = ''; form.sha256 = ''; form.size = 0
      form.minCurrentVersion = ''; form.windowStart = ''; form.windowEnd = ''
      form.forceUpgrade = false; form.releaseNote = ''
      await refreshTasks()
    } else {
      notify(res.message || '发布失败', false)
    }
  } catch (err: any) {
    notify(err?.data?.message ?? err?.message ?? '发布失败', false)
  } finally {
    publishing.value = false
  }
}

const fmtWindow = (iso?: string) => (iso ? new Date(iso).toLocaleString() : '不限')
const pkgName = (url?: string) => (url ? url.split('/').pop() : '-')

// ---------- 任务看板：状态筛选 + 分页 ----------
const TASK_PAGE_SIZE = 10
const taskFilter = ref<'all' | 'active' | 'canceled'>('all')
const allTasks = computed<any[]>(() => tasksData.value?.data?.tasks ?? [])
const filteredTasks = computed(() =>
  taskFilter.value === 'all' ? allTasks.value : allTasks.value.filter((t: any) => t.status === taskFilter.value)
)
const taskPage = ref(1)
const taskTotalPages = computed(() => Math.max(1, Math.ceil(filteredTasks.value.length / TASK_PAGE_SIZE)))
const pagedTasks = computed(() => {
  const start = (taskPage.value - 1) * TASK_PAGE_SIZE
  return filteredTasks.value.slice(start, start + TASK_PAGE_SIZE)
})
watch(taskFilter, () => { taskPage.value = 1 })
watch(allTasks, () => { if (taskPage.value > taskTotalPages.value) taskPage.value = taskTotalPages.value })

// ---------- 看板数字：点击查看设备明细 ----------
const detailOpen = ref(false)
const detailTitle = ref('')
const detailLoading = ref(false)
const detailDevices = ref<any[]>([])
const detailFilter = ref<'reached' | 'success' | 'failed'>('reached')

const detailFiltered = computed(() => {
  if (detailFilter.value === 'reached') return detailDevices.value
  return detailDevices.value.filter((d: any) => d.category === detailFilter.value)
})

const STAGE_TEXT: Record<string, string> = { check: '检查', download: '下载', install: '安装', verify: '校验', rollback: '回滚' }
const RESULT_TEXT: Record<string, string> = { success: '成功', fail: '失败', rollback: '已回滚' }
const stageText = (s?: string) => STAGE_TEXT[s ?? ''] ?? (s || '-')
const resultText = (r?: string) => RESULT_TEXT[r ?? ''] ?? (r || '-')

async function cancelTask(t: any) {
  if (!window.confirm(`确认取消升级任务 ${t.version}（${t.id}）？\n取消后终端不会再拉取该任务。`)) return
  try {
    await $api(`/api/admin/upgrade/tasks/${t.id}`, { method: 'PATCH', body: { action: 'cancel' } })
    notify('已取消该升级任务')
    await refreshTasks()
  } catch (e: any) {
    notify(e?.data?.message ?? e?.message ?? '取消失败', false)
  }
}

async function openDetail(task: any, scope: 'reached' | 'success' | 'failed') {
  detailFilter.value = scope
  const label = scope === 'reached' ? '触达' : scope === 'success' ? '成功' : '失败'
  detailTitle.value = `${label}设备 · ${task.id}`
  detailOpen.value = true
  detailLoading.value = true
  detailDevices.value = []
  try {
    const res = await $api<any>(`/api/admin/upgrade/tasks/${encodeURIComponent(task.id)}/reports`)
    if (res.code === 0) detailDevices.value = res.data.devices ?? []
    else notify(res.message || '加载失败', false)
  } catch (err: any) {
    notify(err?.data?.message ?? err?.message ?? '加载失败', false)
  } finally {
    detailLoading.value = false
  }
}
</script>

<template>
  <div>

    <div class="card">
      <h2>发布升级任务</h2>
      <div class="form-grid">
        <div class="form-item">
          <label>目标版本号（如 2.1.0）</label>
          <input v-model="form.version" placeholder="2.1.0" />
        </div>
        <div class="form-item">
          <label>升级包（上传后自动填写地址与校验值）</label>
          <input type="file" @change="onUploadFile" :disabled="uploading" />
        </div>
        <div class="form-item full">
          <label>包地址（上传自动填入，也可填写外部 URL，需支持 HTTP Range）</label>
          <input v-model="form.packageUrl" placeholder="/packages/xxx.zip 或 https://..." />
        </div>
        <div class="form-item">
          <label>SHA-256</label>
          <input v-model="form.sha256" placeholder="上传后自动填入" class="mono" />
        </div>
        <div class="form-item">
          <label>升级范围</label>
          <select v-model="form.scopeType">
            <option value="all">全部终端</option>
            <option value="deviceIds">指定终端</option>
            <option value="groups">分组</option>
          </select>
        </div>
        <div v-if="form.scopeType === 'deviceIds'" class="form-item full">
          <label>设备 ID 列表（逗号或换行分隔）</label>
          <textarea v-model="form.deviceIds" placeholder="SM-0001, SM-0002" />
        </div>
        <div v-if="form.scopeType === 'groups'" class="form-item full">
          <label>分组名（逗号或换行分隔；可输入已有分组或新建）</label>
          <input v-model="form.groups" list="existing-groups" placeholder="华北区, A组" />
          <datalist id="existing-groups">
            <option v-for="g in existingGroups" :key="g" :value="g" />
          </datalist>
        </div>
        <div class="form-item">
          <label>最低可升级版本（低于此版本的终端不下发，选填）</label>
          <input v-model="form.minCurrentVersion" placeholder="2.0.0" />
        </div>
        <div class="form-item">
          <label>升级时间窗 - 开始（选填，应用切换仅在此窗口执行）</label>
          <input v-model="form.windowStart" type="datetime-local" />
        </div>
        <div class="form-item">
          <label>升级时间窗 - 结束</label>
          <input v-model="form.windowEnd" type="datetime-local" />
        </div>
        <div class="form-item full">
          <label class="checkline">
            <input v-model="form.forceUpgrade" type="checkbox" />
            紧急强更（忽略时间窗立即应用，慎用）
          </label>
        </div>
        <div class="form-item full">
          <label>发布说明（选填）</label>
          <textarea v-model="form.releaseNote" />
        </div>
      </div>
      <div class="actions mt">
        <button class="btn" :disabled="publishing || uploading || !form.version || !form.packageUrl" @click="publish">
          {{ publishing ? '发布中...' : '发布升级任务' }}
        </button>
      </div>
    </div>

    <div class="card">
      <h2>任务看板</h2>
      <div class="toolbar">
        <select v-model="taskFilter">
          <option value="all">全部状态</option>
          <option value="active">进行中</option>
          <option value="canceled">已取消</option>
        </select>
        <span class="muted">共 {{ filteredTasks.length }} 个任务</span>
        <span class="spacer" />
        <button class="btn" @click="navigateTo('/upgrade/publish')">+ 发布升级（新页）</button>
      <button class="btn ghost" @click="refreshTasks()">刷新</button>
      </div>
      <div v-if="pagedTasks.length" class="table-wrap">
        <table class="table">
          <thead>
            <tr>
              <th>任务</th><th>版本</th><th>范围</th><th>时间窗</th><th>强更</th>
              <th>触达</th><th>成功</th><th>失败</th><th>状态</th><th>发布时间</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="t in pagedTasks" :key="t.id">
              <td>
                <div class="mono">{{ t.id }}</div>
                <div class="muted mono" style="max-width: 220px; overflow: hidden; text-overflow: ellipsis">{{ pkgName(t.packageUrl) }}</div>
              </td>
              <td class="mono">v{{ t.version }}</td>
              <td class="muted">
                {{ t.scope.type === 'all' ? '全部终端' : t.scope.type === 'deviceIds' ? `指定 ${t.scope.deviceIds?.length ?? 0} 台` : `分组(${t.scope.groups?.join('/') ?? ''})` }}
              </td>
              <td class="muted">{{ fmtWindow(t.window?.start) }} ~ {{ fmtWindow(t.window?.end) }}</td>
              <td><span v-if="t.forceUpgrade" class="badge err">强更</span><span v-else class="muted">-</span></td>
              <td><button class="link-num" @click="openDetail(t, 'reached')">{{ t.stats.reachedDevices }}</button></td>
              <td><button class="link-num" style="color: var(--ok)" @click="openDetail(t, 'success')">{{ t.stats.successDevices }}</button></td>
              <td><button class="link-num" style="color: var(--err)" @click="openDetail(t, 'failed')">{{ t.stats.failedDevices }}</button></td>
              <td>
                <span class="badge" :class="t.status === 'active' ? 'info' : t.status === 'success' ? 'ok' : 'off'">{{ t.status === 'active' ? '进行中' : t.status === 'success' ? '已完成' : '已取消' }}</span>
                <button v-if="t.status === 'active'" class="btn ghost small" style="margin-left: 6px" @click="cancelTask(t)">取消</button>
              </td>
              <td class="muted">{{ fmtTime(t.createdAt) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="empty">暂无升级任务</div>
      <AppPagination
        v-if="filteredTasks.length"
        :page="taskPage"
        :total-pages="taskTotalPages"
        :total="filteredTasks.length"
        @change="(p: number) => (taskPage = p)"
      />
    </div>

    <AppToast :text="toast.text" :ok="toast.ok" />

    <AppModal :open="detailOpen" :title="detailTitle" width="880px" @close="detailOpen = false">
      <div class="toolbar">
        <button class="btn ghost" :disabled="detailFilter === 'reached'" @click="detailFilter = 'reached'">
          全部（{{ detailDevices.length }}）
        </button>
        <button class="btn ghost" :disabled="detailFilter === 'success'" @click="detailFilter = 'success'">
          成功（{{ detailDevices.filter(d => d.category === 'success').length }}）
        </button>
        <button class="btn ghost" :disabled="detailFilter === 'failed'" @click="detailFilter = 'failed'">
          失败（{{ detailDevices.filter(d => d.category === 'failed').length }}）
        </button>
      </div>
      <div v-if="detailLoading" class="empty">加载中...</div>
      <div v-else-if="detailFiltered.length" class="table-wrap">
        <table class="table">
          <thead>
            <tr><th>设备</th><th>名称</th><th>阶段</th><th>结果</th><th>消息</th><th>时间</th></tr>
          </thead>
          <tbody>
            <tr v-for="d in detailFiltered" :key="d.deviceId">
              <td class="mono">{{ d.deviceId }}</td>
              <td>{{ d.deviceName || '-' }}</td>
              <td class="muted">{{ stageText(d.stage) }}</td>
              <td>
                <span class="badge" :class="d.category === 'success' ? 'ok' : d.category === 'failed' ? 'err' : 'warn'">
                  {{ resultText(d.result) }}
                </span>
              </td>
              <td class="muted" style="max-width: 260px; overflow: hidden; text-overflow: ellipsis">{{ d.message || '-' }}</td>
              <td class="muted">{{ fmtTime(d.ts) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="empty">该分类下暂无设备</div>
    </AppModal>
  </div>
</template>
