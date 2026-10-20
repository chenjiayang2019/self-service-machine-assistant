<script setup lang="ts">
definePageMeta({ keepalive: true , help: '发布升级包（版本号 / 升级范围 / 升级时间），并跟踪各终端执行结果。'})
import { fmtTime } from '~/composables/useFormat'

useHead({ title: '程序管理 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { notify } = useToast()
const { data: tasksData, refresh: refreshTasks } = await useFetch<any>('/api/admin/upgrade/tasks', { default: () => null, $fetch: $api })

// 发布表单已迁到二级页 /upgrade/publish：本页只做任务看板，
// 原先残留的 form / onUploadFile / publish 与 /api/admin/devices/groups 拉取都是死代码，
// 其中 groups 请求还会在每次打开列表页时白跑一次。

const fmtWindow = (iso?: string) => (iso ? new Date(iso).toLocaleString() : '不限')
const pkgName = (url?: string) => (url ? url.split('/').pop() : '-')

// ---------- 任务看板：状态筛选 + 分页 ----------
const TASK_PAGE_SIZE = 10
const taskFilter = ref<'all' | 'active' | 'success' | 'cancelled'>('all')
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

// 由 el-popconfirm 触发，这里不再二次 confirm（原先 popconfirm + window.confirm 会连问两遍）
async function cancelTask(t: any) {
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
            <!-- 状态值以 store 为准：cancelled（双 l）、success，写成 canceled 会筛选为空 -->
            <el-option value="all" label="全部状态" />
            <el-option value="active" label="进行中" />
            <el-option value="success" label="已完成" />
            <el-option value="cancelled" label="已取消" />
          </el-select>
          <el-button type="primary" size="small" @click="navigateTo('/upgrade/publish')">+ 发布升级</el-button>
          <el-button size="small" @click="refreshTasks()">刷新</el-button>
        </div>
      </template>

      <el-table :data="pagedTasks" size="small" stripe scrollbar-always-on empty-text="暂无升级任务">
        <el-table-column label="任务" min-width="200">
          <template #default="{ row }">
            <div class="mono">{{ row.id }}</div>
            <div class="muted mono" style="font-size: 11px;">{{ pkgName(row.packageUrl) }}</div>
          </template>
        </el-table-column>
        <el-table-column label="版本" width="90">
          <template #default="{ row }"><span class="mono">v{{ row.version }}</span></template>
        </el-table-column>
        <el-table-column label="范围" min-width="115">
          <template #default="{ row }">
            <span class="muted">
              {{ row.scope.type === 'all' ? '全部终端' : row.scope.type === 'deviceIds' ? `指定 ${row.scope.deviceIds?.length ?? 0} 台` : `分组(${row.scope.groups?.join('/') ?? ''})` }}
            </span>
          </template>
        </el-table-column>
        <el-table-column label="时间窗" min-width="150">
          <template #default="{ row }">
            <span class="muted">{{ fmtWindow(row.window?.start) }} ~ {{ fmtWindow(row.window?.end) }}</span>
          </template>
        </el-table-column>
        <el-table-column label="强更" width="70">
          <template #default="{ row }">
            <el-tag v-if="row.forceUpgrade" size="small" type="danger" effect="plain">强更</el-tag>
            <span v-else class="muted">-</span>
          </template>
        </el-table-column>
        <el-table-column label="触达" width="70">
          <template #default="{ row }">
            <el-link type="primary" underline="never" @click="openDetail(row, 'reached')">{{ row.stats.reachedDevices }}</el-link>
          </template>
        </el-table-column>
        <el-table-column label="成功" width="70">
          <template #default="{ row }">
            <el-link type="success" underline="never" @click="openDetail(row, 'success')">{{ row.stats.successDevices }}</el-link>
          </template>
        </el-table-column>
        <el-table-column label="失败" width="70">
          <template #default="{ row }">
            <el-link type="danger" underline="never" @click="openDetail(row, 'failed')">{{ row.stats.failedDevices }}</el-link>
          </template>
        </el-table-column>
        <el-table-column label="状态" width="130">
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
        <el-table-column label="发布时间" width="150">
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
