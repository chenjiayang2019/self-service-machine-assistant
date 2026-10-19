<script setup lang="ts">
definePageMeta({ keepalive: true , help: '在自助机空闲（无人使用）时下发系统级命令：重启自助机程序、系统重启、关机。命令执行会中断当前业务，请谨慎使用。'})
import { fmtTime } from '~/composables/useFormat'

useHead({ title: '系统管理 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { toast, notify } = useToast()
const { data: statusData, refresh: refreshStatus } = await useFetch<any>('/api/admin/system/status', { default: () => null, $fetch: $api })
const { data: tasksData, refresh: refreshTasks } = await useFetch<any>('/api/admin/system/tasks', { default: () => null, $fetch: $api })
const { data: groupsData } = await useFetch<any>('/api/admin/devices/groups', { default: () => null, $fetch: $api })
const existingGroups = computed(() => groupsData.value?.data ?? [])
const devices = computed(() => statusData.value?.data?.devices ?? [])
const tasks = computed<any[]>(() => tasksData.value?.data?.tasks ?? [])

function errText(err: any, fallback: string) {
  return err?.data?.message ?? err?.message ?? fallback
}

// ---------- 状态面板：sysmgr 模块 ----------
const sysBadge = (s: any) => {
  if (!s) return { cls: 'off', text: '未上报' }
  if (!s.enabled) return { cls: 'off', text: '未启用' }
  if (s.phase === 'failed') return { cls: 'err', text: '执行失败' }
  if (s.phase === 'executing') return { cls: 'warn', text: '执行中' }
  if (s.phase === 'waiting') return { cls: 'warn', text: '等待空闲' }
  return { cls: 'ok', text: '在线' }
}

// ---------- 系统命令下发 ----------
const cmdBusy = ref('')
const cmdLabels: Record<string, string> = {
  'restart-program': '重启自助机程序',
  reboot: '系统重启',
  shutdown: '关机'
}

// 下发范围（与 nginx 页面一致：全部终端 / 指定终端 / 分组）
const scope = reactive({ type: 'all', deviceIds: '', groups: '' })

async function runCommand(action: string) {
  const label = cmdLabels[action] ?? action
  // reboot/shutdown 为不可逆操作，二次确认
  if (action === 'reboot' || action === 'shutdown') {
    if (!window.confirm(`确定要对目标终端下发「${label}」吗？该操作会在终端空闲时执行，且不可撤销，可能造成业务中断。`)) {
      return
    }
  }
  if (scope.type === 'deviceIds' && !scope.deviceIds.trim()) {
    notify('请填写要下发的设备 ID', false)
    return
  }
  if (scope.type === 'groups' && !scope.groups.trim()) {
    notify('请填写要下发的分组名', false)
    return
  }

  cmdBusy.value = action
  try {
    const res = await $api<any>('/api/admin/system/publish-command', {
      method: 'POST',
      body: {
        action,
        scopeType: scope.type,
        deviceIds: scope.type === 'deviceIds' ? scope.deviceIds.split(/[\s,;，；]+/).filter(Boolean) : undefined,
        groups: scope.type === 'groups' ? scope.groups.split(/[\s,;，；]+/).filter(Boolean) : undefined
      }
    })
    if (res.code === 0) {
      notify(`已下发「${label}」命令，终端空闲时执行`)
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

    <div class="card">
      <h2>各终端系统管理状态</h2>
      <p class="muted" style="margin-top: -6px">仅当终端启用了系统管理插件（config.json 中 enabled=true）时，任务才会被执行。</p>
      <div v-if="devices.length" class="table-wrap">
        <table class="table">
          <thead>
            <tr><th>设备</th><th>分组</th><th>状态</th><th>阶段</th><th>消息</th><th>空闲</th><th>最近操作</th><th>最近上报</th></tr>
          </thead>
          <tbody>
            <tr v-for="d in devices" :key="d.deviceId">
              <td class="mono">{{ d.deviceId }}</td>
              <td class="muted">{{ d.group || '-' }}</td>
              <td><span class="badge" :class="sysBadge(d.sysmgr).cls">{{ sysBadge(d.sysmgr).text }}</span></td>
              <td class="muted mono">{{ d.sysmgr?.phase ?? '-' }}</td>
              <td class="muted" style="max-width: 260px; overflow: hidden; text-overflow: ellipsis">{{ d.sysmgr?.message || '-' }}</td>
              <td class="muted">{{ d.sysmgr ? (d.sysmgr.isIdle ? `空闲 ${d.sysmgr.idleMinutesElapsed ?? 0} 分钟` : '使用中') : '-' }}</td>
              <td class="muted">{{ actionText(d.sysmgr?.lastAction) }}</td>
              <td class="muted">{{ fmtTime(d.lastSeen) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="empty">暂无终端上报系统管理状态</div>
    </div>

    <div class="card">
      <h2>操作</h2>
      <div class="form-grid" style="margin-bottom: 12px">
        <div class="form-item">
          <label>下发范围</label>
          <select v-model="scope.type">
            <option value="all">全部终端</option>
            <option value="deviceIds">指定终端</option>
            <option value="groups">分组</option>
          </select>
        </div>
        <div v-if="scope.type === 'deviceIds'" class="form-item">
          <label>设备 ID（逗号或换行分隔）</label>
          <textarea v-model="scope.deviceIds" placeholder="SM-0001, SM-0002" />
        </div>
        <div v-if="scope.type === 'groups'" class="form-item">
          <label>分组名（逗号或换行分隔）</label>
          <input v-model="scope.groups" list="system-groups" placeholder="华北区, A组" />
          <datalist id="system-groups"><option v-for="g in existingGroups" :key="g" :value="g" /></datalist>
        </div>
      </div>
      <div class="actions">
        <button class="btn ghost" :disabled="!!cmdBusy" @click="runCommand('restart-program')">重启自助机程序</button>
        <button class="btn ghost" :disabled="!!cmdBusy" @click="runCommand('reboot')">系统重启</button>
        <button class="btn ghost" :disabled="!!cmdBusy" @click="runCommand('shutdown')">关机</button>
        <span class="sep" />
        <button class="btn ghost" @click="refreshStatus(); refreshTasks()">刷新</button>
      </div>
      <p class="muted mt">系统重启与关机不可撤销，仅在终端空闲时执行；已下发（pending）的任务不会被重复命中，避免重启死循环。</p>
    </div>

    <div class="card">
      <h2>任务看板</h2>
      <div class="toolbar">
        <select v-model="taskFilter">
          <option value="all">全部状态</option>
          <option value="active">进行中</option>
          <option value="cancelled">已取消</option>
        </select>
        <span class="muted">共 {{ filteredTasks.length }} 个任务</span>
        <span class="spacer" />
        <button class="btn ghost" @click="refreshTasks()">刷新</button>
      </div>
      <div v-if="pagedTasks.length" class="table-wrap">
        <table class="table">
          <thead>
            <tr>
              <th>任务</th><th>类型</th><th>动作</th><th>范围</th>
              <th>触达</th><th>未回执</th><th>成功</th><th>失败</th><th>状态</th><th>时间</th><th></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="t in pagedTasks" :key="t.id">
              <td class="mono">{{ t.id }}</td>
              <td><span class="badge info">{{ taskTypeText[t.type] ?? t.type }}</span></td>
              <td class="mono">{{ actionText(t.action) }}</td>
              <td class="muted">
                {{ t.scope.type === 'all' ? '全部终端' : t.scope.type === 'deviceIds' ? `指定 ${t.scope.deviceIds?.length ?? 0} 台` : `分组(${t.scope.groups?.join('/') ?? ''})` }}
              </td>
              <td><button class="link-num" @click="openTaskDetail(t, 'reached')">{{ t.stats.reachedDevices }}<span v-if="t.stats.targetDevices" class="muted" style="font-size:11px">/{{ t.stats.targetDevices }}</span></button></td>
              <td>
                <span v-if="t.stats.unreachedDevices > 0" style="color: var(--warn); font-weight: 600"
                      :title="`应达 ${t.stats.targetDevices} 台，其中 ${t.stats.unreachedDevices} 台完全没有回执（可能没拉到，或上报丢失）`">
                  {{ t.stats.unreachedDevices }}
                </span>
                <span v-else class="muted">0</span>
              </td>
              <td><button class="link-num" style="color: var(--ok)" @click="openTaskDetail(t, 'success')">{{ t.stats.successDevices }}</button></td>
              <td><button class="link-num" style="color: var(--err)" @click="openTaskDetail(t, 'failed')">{{ t.stats.failedDevices }}</button></td>
              <td><span class="badge" :class="t.status === 'active' ? 'info' : t.status === 'success' ? 'ok' : 'off'">{{ t.status === 'active' ? '进行中' : t.status === 'success' ? '已完成' : '已取消' }}</span></td>
              <td class="muted">{{ fmtTime(t.createdAt) }}</td>
              <td>
                <button v-if="t.status === 'active'" class="btn ghost small" @click="cancelTask(t.id)">取消</button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="empty">暂无系统管理任务</div>
      <AppPagination
        v-if="filteredTasks.length"
        :page="taskPage"
        :total-pages="taskTotalPages"
        :total="filteredTasks.length"
        @change="(p: number) => (taskPage = p)"
      />
    </div>

    <AppToast :text="toast.text" :ok="toast.ok" />

    <AppModal :open="detail.open" :title="detail.title" width="880px" @close="detail.open = false">
      <div class="actions">
        <button class="btn ghost small" :disabled="detail.filter === 'reached'" @click="detail.filter = 'reached'">
          全部（{{ detail.devices.length }}）
        </button>
        <button class="btn ghost small" :disabled="detail.filter === 'success'" @click="detail.filter = 'success'">
          成功（{{ detail.devices.filter(d => d.category === 'success').length }}）
        </button>
        <button class="btn ghost small" :disabled="detail.filter === 'failed'" @click="detail.filter = 'failed'">
          失败（{{ detail.devices.filter(d => d.category === 'failed').length }}）
        </button>
      </div>
      <div v-if="detail.loading" class="empty">加载中...</div>
      <div v-else-if="detailFiltered.length" class="table-wrap mt">
        <table class="table">
          <thead>
            <tr><th>设备</th><th>名称</th><th>类型</th><th>阶段</th><th>结果</th><th>消息</th><th>时间</th></tr>
          </thead>
          <tbody>
            <tr v-for="d in detailFiltered" :key="d.deviceId">
              <td class="mono">{{ d.deviceId }}</td>
              <td>{{ d.deviceName || '-' }}</td>
              <td class="muted">{{ taskTypeText[d.type] ?? d.type ?? '-' }}</td>
              <td class="muted">{{ stageText(d.stage) }}</td>
              <td>
                <span class="badge" :class="d.category === 'success' ? 'ok' : d.category === 'failed' ? 'err' : 'warn'">
                  {{ resultText(d.result) }}
                </span>
              </td>
              <td class="muted" style="max-width: 240px; overflow: hidden; text-overflow: ellipsis">{{ d.message || '-' }}</td>
              <td class="muted">{{ fmtTime(d.ts) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="empty">该分类下暂无设备</div>
    </AppModal>
  </div>
</template>

<style scoped>
.sep { flex: 1; }
.btn.small { padding: 5px 10px; font-size: 12px; }
</style>
