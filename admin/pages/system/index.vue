<script setup lang="ts">
definePageMeta({ keepalive: true , help: '在自助机空闲（无人使用）时下发系统级命令：重启自助机程序、系统重启、关机。命令执行会中断当前业务，请谨慎使用。'})
import { fmtTime } from '~/composables/useFormat'

useHead({ title: '系统管理 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { notify } = useToast()
const { data: statusData, refresh: refreshStatus } = await useFetch<any>('/api/admin/system/status', { default: () => null, $fetch: $api })
const { data: tasksData, refresh: refreshTasks } = await useFetch<any>('/api/admin/system/tasks', { default: () => null, $fetch: $api })
const devices = computed(() => statusData.value?.data?.devices ?? [])
const tasks = computed<any[]>(() => tasksData.value?.data?.tasks ?? [])

function errText(err: any, fallback: string) {
  return err?.data?.message ?? err?.message ?? fallback
}

// ---------- 状态面板：sysmgr 模块 ----------
/** 系统管理状态 → el-tag 类型（迁移时只取了 text，颜色一律按 enabled 给绿，执行失败/等待空闲也显示绿色） */
const sysBadge = (s: any) => {
  if (!s) return { type: 'info' as const, text: '未上报' }
  if (!s.enabled) return { type: 'info' as const, text: '未启用' }
  if (s.phase === 'failed') return { type: 'danger' as const, text: '执行失败' }
  if (s.phase === 'executing') return { type: 'warning' as const, text: '执行中' }
  if (s.phase === 'waiting') return { type: 'warning' as const, text: '等待空闲' }
  // 关机/系统重启已进入右下角倒计时，现场可取消：单独提示，别让它显示成普通「执行中」
  if (s.phase === 'confirming') return { type: 'danger' as const, text: '现场确认中' }
  return { type: 'success' as const, text: '在线' }
}

// ---------- 系统命令下发 ----------
const cmdLabels: Record<string, string> = {
  'restart-program': '重启自助机程序',
  reboot: '系统重启',
  shutdown: '关机'
}

// ---------- 任务取消 ----------
async function cancelTask(id: string) {
  try {
    const res = await $api<any>(`/api/admin/system/tasks/${id}`, { method: 'PATCH', body: { action: 'cancel' } })
    if (res.code === 0) {
      notify(`任务 ${id} 已取消`)
      await refreshTasks()
    } else {
      notify(res.message || '取消失败', false)
    }
  } catch (err: any) {
    notify(errText(err, '取消失败'), false)
  }
}

const taskTypeText: Record<string, string> = { command: '控制命令' }
const actionText = (a?: string) => cmdLabels[a ?? ''] ?? (a || '-')

// ---------- 任务看板：状态筛选 + 分页 ----------
const TASK_PAGE_SIZE = 10
const taskFilter = ref('all')
const filteredTasks = computed(() =>
  taskFilter.value === 'all' ? tasks.value : tasks.value.filter((t: any) => t.status === taskFilter.value)
)
const taskPage = ref(1)
const taskTotalPages = computed(() => Math.max(1, Math.ceil(filteredTasks.value.length / TASK_PAGE_SIZE)))
const pagedTasks = computed(() => {
  const start = (taskPage.value - 1) * TASK_PAGE_SIZE
  return filteredTasks.value.slice(start, start + TASK_PAGE_SIZE)
})
watch(taskFilter, () => { taskPage.value = 1 })
watch(tasks, () => { if (taskPage.value > taskTotalPages.value) taskPage.value = taskTotalPages.value })

// ---------- 看板数字：点击查看设备明细 ----------
const detail = reactive({
  open: false,
  loading: false,
  title: '',
  filter: 'reached' as 'reached' | 'success' | 'failed',
  devices: [] as any[]
})
const detailFiltered = computed(() =>
  detail.filter === 'reached' ? detail.devices : detail.devices.filter((d: any) => d.category === detail.filter)
)
const STAGE_TEXT: Record<string, string> = { command: '命令下发', verify: '启动确认' }
const RESULT_TEXT: Record<string, string> = { success: '成功', fail: '失败', pending: '进行中' }
const stageText = (s?: string) => STAGE_TEXT[s ?? ''] ?? (s || '-')
const resultText = (r?: string) => RESULT_TEXT[r ?? ''] ?? (r || '-')

async function openTaskDetail(task: any, scopeType: 'reached' | 'success' | 'failed') {
  const label = scopeType === 'reached' ? '触达' : scopeType === 'success' ? '成功' : '失败'
  detail.filter = scopeType
  detail.title = `${label}设备 · ${task.id}`
  detail.open = true
  detail.loading = true
  detail.devices = []
  try {
    const res = await $api<any>(`/api/admin/system/tasks/${encodeURIComponent(task.id)}/reports`)
    if (res.code === 0) detail.devices = res.data.devices ?? []
    else notify(res.message || '加载失败', false)
  } catch (err: any) {
    notify(errText(err, '加载失败'), false)
  } finally {
    detail.loading = false
  }
}
</script>

<template>
  <div>
    <el-card shadow="never" class="mb">
      <template #header>
        <div class="card-head">
          <span>各终端系统管理状态</span>
          <span class="muted">仅当终端启用了系统管理插件（config.json 中 enabled=true）时任务才会执行</span>
        </div>
      </template>
      <el-table :data="devices" size="small" stripe scrollbar-always-on empty-text="暂无终端上报系统管理状态">
        <el-table-column label="设备" min-width="200" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono">{{ row.deviceId }}</span></template>
        </el-table-column>
        <el-table-column label="分组" min-width="120">
          <template #default="{ row }">
            <el-tag v-for="g in (row.groups ?? [])" :key="g" size="small" effect="plain" style="margin-right: 4px;">{{ g }}</el-tag>
            <span v-if="!(row.groups ?? []).length" class="muted">-</span>
          </template>
        </el-table-column>
        <el-table-column label="状态" width="110">
          <template #default="{ row }">
            <el-tag size="small" effect="plain" :type="sysBadge(row.sysmgr).type">
              {{ sysBadge(row.sysmgr).text }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="阶段" width="110">
          <template #default="{ row }"><span class="mono muted">{{ row.sysmgr?.phase ?? '-' }}</span></template>
        </el-table-column>
        <el-table-column label="消息" min-width="160" show-overflow-tooltip>
          <template #default="{ row }"><span class="muted">{{ row.sysmgr?.message || '-' }}</span></template>
        </el-table-column>
        <el-table-column label="空闲" width="120">
          <template #default="{ row }">
            <span class="muted">{{ row.sysmgr ? (row.sysmgr.isIdle ? `空闲 ${row.sysmgr.idleMinutesElapsed ?? 0} 分钟` : '使用中') : '-' }}</span>
          </template>
        </el-table-column>
        <el-table-column label="最近操作" width="120">
          <template #default="{ row }"><span class="muted">{{ actionText(row.sysmgr?.lastAction) }}</span></template>
        </el-table-column>
        <el-table-column label="最近上报" width="150">
          <template #default="{ row }"><span class="muted">{{ fmtTime(row.lastSeen) }}</span></template>
        </el-table-column>
      </el-table>
    </el-card>

    <el-card shadow="never" class="mb">
      <div class="op-row">
        <el-button type="primary" @click="navigateTo('/system/publish')">+ 下发命令</el-button>
        <span style="flex: 1"></span>
        <el-button @click="refreshStatus(); refreshTasks()">刷新</el-button>
      </div>
      <el-alert
        type="warning"
        :closable="false"
        show-icon
        style="margin-top: 10px;"
        title="系统重启与关机不可撤销，仅在终端空闲时执行；已下发（pending）的任务不会被重复命中，避免重启死循环。"
      />
    </el-card>

    <el-card shadow="never">
      <template #header>
        <div class="card-head">
          <span>任务看板</span>
          <span class="muted">共 {{ filteredTasks.length }} 个任务</span>
          <span style="flex: 1"></span>
          <el-select v-model="taskFilter" size="small" style="width: 130px;">
            <!-- 状态值以 store 为准：cancelled（双 l）、success -->
            <el-option value="all" label="全部状态" />
            <el-option value="active" label="进行中" />
            <el-option value="success" label="已完成" />
            <el-option value="cancelled" label="已取消" />
          </el-select>
          <el-button size="small" @click="refreshTasks()">刷新</el-button>
        </div>
      </template>

      <el-table :data="pagedTasks" size="small" stripe scrollbar-always-on empty-text="暂无系统管理任务">
        <el-table-column label="任务" min-width="170">
          <template #default="{ row }"><span class="mono">{{ row.id }}</span></template>
        </el-table-column>
        <el-table-column label="类型" width="100">
          <template #default="{ row }">
            <el-tag size="small" effect="plain">{{ taskTypeText[row.type] ?? row.type }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column label="动作" width="110">
          <template #default="{ row }"><span class="mono">{{ actionText(row.action) }}</span></template>
        </el-table-column>
        <el-table-column label="范围" min-width="110">
          <template #default="{ row }">
            <span class="muted">
              {{ row.scope.type === 'all' ? '全部终端' : row.scope.type === 'deviceIds' ? `指定 ${row.scope.deviceIds?.length ?? 0} 台` : `分组(${row.scope.groups?.join('/') ?? ''})` }}
            </span>
          </template>
        </el-table-column>
        <el-table-column label="触达" width="80">
          <template #default="{ row }">
            <el-link type="primary" underline="never" @click="openTaskDetail(row, 'reached')">
              {{ row.stats.reachedDevices }}<span v-if="row.stats.targetDevices" class="muted" style="font-size: 11px;">/{{ row.stats.targetDevices }}</span>
            </el-link>
          </template>
        </el-table-column>
        <el-table-column label="未回执" width="80">
          <template #default="{ row }">
            <el-tooltip v-if="row.stats.unreachedDevices > 0" :content="`应达 ${row.stats.targetDevices} 台，其中 ${row.stats.unreachedDevices} 台完全没有回执（可能没拉到，或上报丢失）`">
              <el-tag size="small" type="warning" effect="plain">{{ row.stats.unreachedDevices }}</el-tag>
            </el-tooltip>
            <span v-else class="muted">0</span>
          </template>
        </el-table-column>
        <el-table-column label="成功" width="80">
          <template #default="{ row }">
            <el-link type="success" underline="never" @click="openTaskDetail(row, 'success')">{{ row.stats.successDevices }}</el-link>
          </template>
        </el-table-column>
        <el-table-column label="失败" width="80">
          <template #default="{ row }">
            <el-link type="danger" underline="never" @click="openTaskDetail(row, 'failed')">{{ row.stats.failedDevices }}</el-link>
          </template>
        </el-table-column>
        <el-table-column label="状态" width="130">
          <template #default="{ row }">
            <el-tag size="small" effect="plain" :type="row.status === 'active' ? 'primary' : row.status === 'success' ? 'success' : 'info'">
              {{ row.status === 'active' ? '进行中' : row.status === 'success' ? '已完成' : '已取消' }}
            </el-tag>
            <el-popconfirm
              v-if="row.status === 'active'"
              title="取消该命令任务？取消后终端不会再拉取。"
              confirm-button-text="取消任务"
              cancel-button-text="返回"
              @confirm="cancelTask(row.id)"
            >
              <template #reference>
                <el-button link type="danger" size="small" style="margin-left: 6px;">取消</el-button>
              </template>
            </el-popconfirm>
          </template>
        </el-table-column>
        <el-table-column label="时间" width="150">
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

    <el-dialog v-model="detail.open" :title="detail.title" width="880px">
      <el-radio-group v-model="detail.filter" style="margin-bottom: 10px;">
        <el-radio-button value="reached">全部（{{ detail.devices.length }}）</el-radio-button>
        <el-radio-button value="success">成功（{{ detail.devices.filter(d => d.category === 'success').length }}）</el-radio-button>
        <el-radio-button value="failed">失败（{{ detail.devices.filter(d => d.category === 'failed').length }}）</el-radio-button>
      </el-radio-group>

      <el-table :data="detailFiltered" size="small" stripe v-loading="detail.loading" empty-text="该分类下暂无设备" max-height="440">
        <el-table-column label="设备" min-width="220">
          <template #default="{ row }"><span class="mono">{{ row.deviceId }}</span></template>
        </el-table-column>
        <el-table-column label="名称" min-width="120">
          <template #default="{ row }">{{ row.deviceName || '-' }}</template>
        </el-table-column>
        <el-table-column label="类型" width="100">
          <template #default="{ row }"><span class="muted">{{ taskTypeText[row.type] ?? row.type ?? '-' }}</span></template>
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
.op-row { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.mb { margin-bottom: 16px; }
.pager { display: flex; justify-content: flex-end; margin-top: 12px; }
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
</style>
