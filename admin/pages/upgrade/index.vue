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
    <el-card shadow="never">
      <template #header>
        <div class="card-head">
          <span>任务看板</span>
          <span class="muted">共 {{ filteredTasks.length }} 个任务</span>
          <span style="flex: 1"></span>
          <el-select v-model="taskFilter" size="small" style="width: 130px;">
            <el-option value="all" label="全部状态" />
            <el-option value="active" label="进行中" />
            <el-option value="canceled" label="已取消" />
          </el-select>
          <el-button type="primary" size="small" @click="navigateTo('/upgrade/publish')">+ 发布升级</el-button>
          <el-button size="small" @click="refreshTasks()">刷新</el-button>
        </div>
      </template>

      <el-table :data="pagedTasks" size="small" stripe empty-text="暂无升级任务">
        <el-table-column label="任务" min-width="230">
          <template #default="{ row }">
            <div class="mono">{{ row.id }}</div>
            <div class="muted mono" style="font-size: 11px;">{{ pkgName(row.packageUrl) }}</div>
          </template>
        </el-table-column>
        <el-table-column label="版本" width="100">
          <template #default="{ row }"><span class="mono">v{{ row.version }}</span></template>
        </el-table-column>
        <el-table-column label="范围" min-width="130">
          <template #default="{ row }">
            <span class="muted">
              {{ row.scope.type === 'all' ? '全部终端' : row.scope.type === 'deviceIds' ? `指定 ${row.scope.deviceIds?.length ?? 0} 台` : `分组(${row.scope.groups?.join('/') ?? ''})` }}
            </span>
          </template>
        </el-table-column>
        <el-table-column label="时间窗" min-width="200">
          <template #default="{ row }">
            <span class="muted">{{ fmtWindow(row.window?.start) }} ~ {{ fmtWindow(row.window?.end) }}</span>
          </template>
        </el-table-column>
        <el-table-column label="强更" width="80">
          <template #default="{ row }">
            <el-tag v-if="row.forceUpgrade" size="small" type="danger" effect="plain">强更</el-tag>
            <span v-else class="muted">-</span>
          </template>
        </el-table-column>
        <el-table-column label="触达" width="80">
          <template #default="{ row }">
            <el-link type="primary" :underline="false" @click="openDetail(row, 'reached')">{{ row.stats.reachedDevices }}</el-link>
          </template>
        </el-table-column>
        <el-table-column label="成功" width="80">
          <template #default="{ row }">
            <el-link type="success" :underline="false" @click="openDetail(row, 'success')">{{ row.stats.successDevices }}</el-link>
          </template>
        </el-table-column>
        <el-table-column label="失败" width="80">
          <template #default="{ row }">
            <el-link type="danger" :underline="false" @click="openDetail(row, 'failed')">{{ row.stats.failedDevices }}</el-link>
          </template>
        </el-table-column>
        <el-table-column label="状态" width="160">
          <template #default="{ row }">
            <el-tag size="small" effect="plain" :type="row.status === 'active' ? 'primary' : row.status === 'success' ? 'success' : 'info'">
              {{ row.status === 'active' ? '进行中' : row.status === 'success' ? '已完成' : '已取消' }}
            </el-tag>
            <el-popconfirm
              v-if="row.status === 'active'"
              :title="`取消升级任务 ${row.version}？取消后终端不会再拉取。`"
              confirm-button-text="取消任务"
              cancel-button-text="返回"
              @confirm="cancelTask(row)"
            >
              <template #reference>
                <el-button link type="danger" size="small" style="margin-left: 6px;">取消</el-button>
              </template>
            </el-popconfirm>
          </template>
        </el-table-column>
        <el-table-column label="发布时间" width="170">
          <template #default="{ row }"><span class="muted">{{ fmtTime(row.createdAt) }}</span></template>
        </el-table-column>
      </el-table>

      <div class="pager">
        <el-pagination
          v-model:current-page="taskPage"
          :page-size="TASK_PAGE_SIZE"
          :total="filteredTasks.length"
          layout="total, prev, pager, next"
          background
          hide-on-single-page
        />
      </div>
    </el-card>

    <el-dialog v-model="detailOpen" :title="detailTitle" width="880px">
      <el-radio-group v-model="detailFilter" style="margin-bottom: 10px;">
        <el-radio-button value="reached">全部（{{ detailDevices.length }}）</el-radio-button>
        <el-radio-button value="success">成功（{{ detailDevices.filter(d => d.category === 'success').length }}）</el-radio-button>
        <el-radio-button value="failed">失败（{{ detailDevices.filter(d => d.category === 'failed').length }}）</el-radio-button>
      </el-radio-group>

      <el-table :data="detailFiltered" size="small" stripe v-loading="detailLoading" empty-text="该分类下暂无设备" max-height="440">
        <el-table-column label="设备" min-width="220">
          <template #default="{ row }"><span class="mono">{{ row.deviceId }}</span></template>
        </el-table-column>
        <el-table-column label="名称" min-width="120">
          <template #default="{ row }">{{ row.deviceName || '-' }}</template>
        </el-table-column>
        <el-table-column label="阶段" width="100">
          <template #default="{ row }"><span class="muted">{{ stageText(row.stage) }}</span></template>
        </el-table-column>
        <el-table-column label="结果" width="100">
          <template #default="{ row }">
            <el-tag size="small" effect="plain" :type="row.category === 'success' ? 'success' : row.category === 'failed' ? 'danger' : 'warning'">
              {{ resultText(row.result) }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="消息" min-width="200" show-overflow-tooltip>
          <template #default="{ row }"><span class="muted">{{ row.message || '-' }}</span></template>
        </el-table-column>
        <el-table-column label="时间" width="170">
          <template #default="{ row }"><span class="muted">{{ fmtTime(row.ts) }}</span></template>
        </el-table-column>
      </el-table>
    </el-dialog>
  </div>
</template>

<style scoped>
.card-head { display: flex; align-items: center; gap: 10px; }
.card-head .muted { font-size: 12.5px; color: var(--muted, #94a3b8); }
.pager { display: flex; justify-content: flex-end; margin-top: 12px; }
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
</style>
