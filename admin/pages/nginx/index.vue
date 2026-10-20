<script setup lang="ts">
definePageMeta({ keepalive: true , help: '在不影响自助机使用的前提下（终端空闲时执行），差分更新前端静态内容、下发前端配置、控制前端服务。'})
import { fmtTime } from '~/composables/useFormat'

useHead({ title: '前端管理 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { notify } = useToast()
const { data: statusData, refresh: refreshStatus } = await useFetch<any>('/api/admin/nginx/status', { default: () => null, $fetch: $api })
const { data: tasksData, refresh: refreshTasks } = await useFetch<any>('/api/admin/nginx/tasks', { default: () => null, $fetch: $api })
const devices = computed(() => statusData.value?.data?.devices ?? [])
const tasks = computed<any[]>(() => tasksData.value?.data?.tasks ?? [])

function errText(err: any, fallback: string) {
  return err?.data?.message ?? err?.message ?? fallback
}

const pkgName = (url?: string) => (url ? url.split('/').pop() : '-')
/** 前端服务状态 → el-tag 类型（迁移时只取了 text，颜色一律按 enabled 给绿，未运行/未启用都显示绿色，会误导运维） */
const nginxBadge = (n: any) => {
  if (!n) return { type: 'info' as const, text: '未上报' }
  if (!n.enabled) return { type: 'info' as const, text: '未启用' }
  return n.running ? { type: 'success' as const, text: '运行中' } : { type: 'danger' as const, text: '未运行' }
}


// ---------- nginx 控制命令 ----------
const cmdBusy = ref('')
const { confirm } = useConfirm()
const cmdLabels: Record<string, string> = { reload: '热加载配置', restart: '重启前端服务', start: '启动前端服务', stop: '停止前端服务' }
async function runCommand(action: string) {
  // stop/restart 会影响服务可用性，二次确认
  if (action === 'stop' || action === 'restart') {
    const ok = await confirm(
      `确定要对全部终端下发「${cmdLabels[action]}」吗？\n该操作会在终端空闲时执行，可能造成短时服务不可用。`,
      '下发控制命令'
    )
    if (!ok) return
  }
  cmdBusy.value = action
  try {
    const res = await $api<any>('/api/admin/nginx/publish-command', {
      method: 'POST',
      body: { action, scopeType: 'all' }
    })
    if (res.code === 0) {
      notify(`已下发「${cmdLabels[action]}」命令，终端空闲时执行`)
      await refreshTasks()
    } else {
      notify(res.message || '下发失败', false)
    }
  } catch (err: any) {
    notify(errText(err, '下发失败'), false)
  } finally {
    cmdBusy.value = ''
  }
}

// ---------- 任务取消 ----------
async function cancelTask(id: string) {
  try {
    const res = await $api<any>(`/api/admin/nginx/tasks/${id}`, { method: 'PATCH', body: { action: 'cancel' } })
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

const taskTypeText: Record<string, string> = { web: 'web 前端', config: '配置文件', command: '控制命令' }

// ---------- 任务看板：类型/状态筛选 + 分页 ----------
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
const STAGE_TEXT: Record<string, string> = { deploy: '部署', check: '校验', reload: '热加载', restart: '重启', start: '启动', stop: '停止', command: '命令' }
const RESULT_TEXT: Record<string, string> = { success: '成功', fail: '失败', pending: '进行中' }
const stageText = (s?: string) => STAGE_TEXT[s ?? ''] ?? (s || '-')
const resultText = (r?: string) => RESULT_TEXT[r ?? ''] ?? (r || '-')

async function openTaskDetail(task: any, scope: 'reached' | 'success' | 'failed') {
  const label = scope === 'reached' ? '触达' : scope === 'success' ? '成功' : '失败'
  detail.filter = scope
  detail.title = `${label}设备 · ${task.id}`
  detail.open = true
  detail.loading = true
  detail.devices = []
  try {
    const res = await $api<any>(`/api/admin/nginx/tasks/${encodeURIComponent(task.id)}/reports`)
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
          <span>各终端前端服务状态</span>
          <span class="muted">仅当终端开启了前端服务插件（plugin.nginx.enabled）时任务才会执行</span>
        </div>
      </template>
      <el-table :data="devices" size="small" stripe scrollbar-always-on empty-text="暂无终端上报前端服务状态">
        <el-table-column label="设备" min-width="220">
          <template #default="{ row }"><span class="mono">{{ row.deviceId }}</span></template>
        </el-table-column>
        <el-table-column label="分组" min-width="150">
          <template #default="{ row }">
            <el-tag v-for="g in (row.groups ?? [])" :key="g" size="small" effect="plain" style="margin-right: 4px;">{{ g }}</el-tag>
            <span v-if="!(row.groups ?? []).length" class="muted">-</span>
          </template>
        </el-table-column>
        <el-table-column label="前端服务" width="120">
          <template #default="{ row }">
            <el-tag size="small" effect="plain" :type="nginxBadge(row.nginx).type">
              {{ nginxBadge(row.nginx).text }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="端口" width="90">
          <template #default="{ row }"><span class="mono">{{ row.nginx?.port ?? '-' }}</span></template>
        </el-table-column>
        <el-table-column label="站点目录" min-width="240" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono muted">{{ row.nginx?.rootDir ?? '-' }}</span></template>
        </el-table-column>
        <el-table-column label="最近上报" width="180">
          <template #default="{ row }"><span class="muted">{{ fmtTime(row.lastSeen) }}</span></template>
        </el-table-column>
      </el-table>
    </el-card>

    <el-card shadow="never" class="mb">
      <div class="op-row">
        <el-button type="primary" @click="navigateTo('/nginx/publish')">+ 发布网页</el-button>
        <el-button @click="navigateTo('/nginx/config')">配置编辑</el-button>
        <span class="divider" />
        <el-button :disabled="!!cmdBusy" @click="runCommand('reload')">热加载配置</el-button>
        <el-button :disabled="!!cmdBusy" @click="runCommand('restart')">重启服务</el-button>
        <el-button :disabled="!!cmdBusy" @click="runCommand('start')">启动服务</el-button>
        <el-button :disabled="!!cmdBusy" @click="runCommand('stop')">停止服务</el-button>
        <span style="flex: 1"></span>
        <el-button @click="refreshStatus(); refreshTasks()">刷新</el-button>
      </div>
    </el-card>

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
          <el-button size="small" @click="refreshTasks()">刷新</el-button>
        </div>
      </template>

      <el-table :data="pagedTasks" size="small" stripe scrollbar-always-on empty-text="暂无前端任务">
        <el-table-column label="任务" min-width="190">
          <template #default="{ row }">
            <div class="mono">{{ row.id }}</div>
            <div class="muted mono" style="font-size: 11px;">
              {{ row.type === 'web' ? pkgName(row.packageUrl) : (row.action ?? '-') }}
            </div>
          </template>
        </el-table-column>
        <el-table-column label="类型" width="100">
          <template #default="{ row }">
            <el-tag size="small" effect="plain">{{ taskTypeText[row.type] ?? row.type }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column label="版本/动作" width="120">
          <template #default="{ row }">
            <span class="mono">{{ row.type === 'web' ? 'v' + row.version : (row.action ?? row.version) }}</span>
          </template>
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
              title="取消该任务？取消后终端不会再拉取。"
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
.divider { width: 1px; height: 22px; background: var(--border, #e5e7eb); margin: 0 4px; }
.mb { margin-bottom: 16px; }
.pager { display: flex; justify-content: flex-end; margin-top: 12px; }
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
</style>
