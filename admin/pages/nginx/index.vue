<script setup lang="ts">
definePageMeta({ keepalive: true , help: '在不影响自助机使用的前提下（终端空闲时执行），差分更新前端静态内容、下发前端配置、控制前端服务。'})
import { fmtTime } from '~/composables/useFormat'

useHead({ title: '前端管理 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { toast, notify } = useToast()
const { data: statusData, refresh: refreshStatus } = await useFetch<any>('/api/admin/nginx/status', { default: () => null, $fetch: $api })
const { data: tasksData, refresh: refreshTasks } = await useFetch<any>('/api/admin/nginx/tasks', { default: () => null, $fetch: $api })
const { data: groupsData } = await useFetch<any>('/api/admin/devices/groups', { default: () => null, $fetch: $api })
const existingGroups = computed(() => groupsData.value?.data ?? [])
const devices = computed(() => statusData.value?.data?.devices ?? [])
const tasks = computed<any[]>(() => tasksData.value?.data?.tasks ?? [])

function errText(err: any, fallback: string) {
  return err?.data?.message ?? err?.message ?? fallback
}

const pkgName = (url?: string) => (url ? url.split('/').pop() : '-')
const nginxBadge = (n: any) => {
  if (!n) return { cls: 'off', text: '未上报' }
  if (!n.enabled) return { cls: 'off', text: '未启用' }
  return n.running ? { cls: 'ok', text: '运行中' } : { cls: 'err', text: '未运行' }
}

// ---------- 发布 web 升级包 ----------
const web = reactive({
  open: false,
  uploading: false,
  publishing: false,
  version: '',
  packageUrl: '',
  sha256: '',
  size: 0,
  originalName: '',
  diff: null as any,
  scopeType: 'all',
  deviceIds: '',
  groups: '',
  force: false
})

function openWebModal() {
  Object.assign(web, {
    open: true, uploading: false, publishing: false, version: '',
    packageUrl: '', sha256: '', size: 0, originalName: '', diff: null,
    scopeType: 'all', deviceIds: '', groups: '', force: false
  })
}

async function onWebFile(e: Event) {
  const input = e.target as HTMLInputElement
  const file = input.files?.[0]
  if (!file) return
  web.uploading = true
  notify('')
  try {
    const fd = new FormData()
    fd.append('file', file)
    const res = await $api<any>('/api/admin/nginx/upload', { method: 'POST', body: fd })
    if (res.code === 0) {
      web.packageUrl = res.data.packageUrl
      web.sha256 = res.data.sha256
      web.size = res.data.size
      web.originalName = res.data.originalName
      web.diff = res.data.diff
      notify(`已上传并完成差异化分析：${res.data.originalName}`)
    } else {
      notify(res.message || '上传失败', false)
    }
  } catch (err: any) {
    notify(errText(err, '上传失败'), false)
  } finally {
    web.uploading = false
    input.value = ''
  }
}

async function publishWeb() {
  web.publishing = true
  try {
    const res = await $api<any>('/api/admin/nginx/publish-web', {
      method: 'POST',
      body: {
        version: web.version,
        packageUrl: web.packageUrl,
        sha256: web.sha256,
        size: web.size,
        scopeType: web.scopeType,
        deviceIds: web.scopeType === 'deviceIds' ? web.deviceIds.split(/[\s,;，；]+/).filter(Boolean) : undefined,
        groups: web.scopeType === 'groups' ? web.groups.split(/[\s,;，；]+/).filter(Boolean) : undefined,
        force: web.force
      }
    })
    if (res.code === 0) {
      notify(`web 任务 ${res.data.id} 已发布，终端将在空闲时自动更新`)
      web.open = false
      await refreshTasks()
    } else {
      notify(res.message || '发布失败', false)
    }
  } catch (err: any) {
    notify(errText(err, '发布失败'), false)
  } finally {
    web.publishing = false
  }
}

// ---------- 配置文件更新 nginx ----------
const cfg = reactive({
  open: false,
  loading: false,
  publishing: false,
  configText: '',
  source: '',
  deviceId: '',
  scopeType: 'all',
  deviceIds: '',
  groups: '',
  warnings: [] as string[]
})

async function loadConfigBaseline(deviceId?: string) {
  cfg.loading = true
  try {
    const url = deviceId ? `/api/admin/nginx/config?deviceId=${encodeURIComponent(deviceId)}` : '/api/admin/nginx/config'
    const res = await $api<any>(url)
    if (res.code === 0) {
      cfg.configText = res.data.configText
      cfg.source = res.data.source
    }
  } catch (err: any) {
    notify(errText(err, '加载配置失败'), false)
  } finally {
    cfg.loading = false
  }
}

async function openConfigModal() {
  Object.assign(cfg, {
    open: true, configText: '', source: '', deviceId: '', scopeType: 'all',
    deviceIds: '', groups: '', warnings: []
  })
  await loadConfigBaseline()
}

function insertSnippet(text: string) {
  cfg.configText = (cfg.configText ?? '') + '\n' + text
}

async function publishConfig() {
  cfg.publishing = true
  cfg.warnings = []
  try {
    const res = await $api<any>('/api/admin/nginx/publish-config', {
      method: 'POST',
      body: {
        configText: cfg.configText,
        scopeType: cfg.scopeType,
        deviceIds: cfg.scopeType === 'deviceIds' ? cfg.deviceIds.split(/[\s,;，；]+/).filter(Boolean) : undefined,
        groups: cfg.scopeType === 'groups' ? cfg.groups.split(/[\s,;，；]+/).filter(Boolean) : undefined
      }
    })
    if (res.code === 0) {
      cfg.warnings = res.data.warnings ?? []
      notify(`配置任务 ${res.data.task.id} 已发布；终端空闲时校验并热加载（失败将保留旧配置）`)
      if (!cfg.warnings.length) cfg.open = false
      await refreshTasks()
    } else {
      notify(res.message || '发布失败', false)
    }
  } catch (err: any) {
    notify(errText(err, '发布失败'), false)
  } finally {
    cfg.publishing = false
  }
}

// ---------- nginx 控制命令 ----------
const cmdBusy = ref('')
const cmdLabels: Record<string, string> = { reload: '热加载配置', restart: '重启前端服务', start: '启动前端服务', stop: '停止前端服务' }
async function runCommand(action: string) {
  // stop/restart 会影响服务可用性，二次确认
  if ((action === 'stop' || action === 'restart')
    && !window.confirm(`确定要对全部终端下发「${cmdLabels[action]}」吗？该操作会在终端空闲时执行，可能造成短时服务不可用。`)) {
    return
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
const diffTotal = computed(() => {
  const d = web.diff
  return d ? d.addedCount + d.changedCount + d.removedCount : 0
})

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

    <div class="card">
      <h2>各终端前端服务状态</h2>
      <p class="muted" style="margin-top: -6px">仅当终端开启了「前端服务」运行插件（远程配置项 <span class="mono">plugin.nginx.enabled</span>）时，任务才会被执行。</p>
      <div v-if="devices.length" class="table-wrap">
        <table class="table">
          <thead>
            <tr><th>设备</th><th>分组</th><th>前端服务</th><th>端口</th><th>站点目录</th><th>最近上报</th></tr>
          </thead>
          <tbody>
            <tr v-for="d in devices" :key="d.deviceId">
              <td class="mono">{{ d.deviceId }}</td>
              <td class="muted">{{ d.group || '-' }}</td>
              <td><span class="badge" :class="nginxBadge(d.nginx).cls">{{ nginxBadge(d.nginx).text }}</span></td>
              <td class="mono">{{ d.nginx?.port ?? '-' }}</td>
              <td class="muted mono" style="max-width: 260px; overflow: hidden; text-overflow: ellipsis">{{ d.nginx?.rootDir ?? '-' }}</td>
              <td class="muted">{{ fmtTime(d.lastSeen) }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="empty">暂无终端上报前端服务状态</div>
    </div>

    <div class="card">
      <h2>操作</h2>
      <div class="actions">
        <button class="btn" @click="openWebModal">发布 web 升级包</button>
        <button class="btn" @click="openConfigModal">更新前端配置</button>
        <span class="sep" />
        <button class="btn" @click="navigateTo('/nginx/publish')">+ 发布网页（新页）</button>
        <button class="btn ghost" :disabled="!!cmdBusy" @click="runCommand('reload')">热加载配置</button>
        <button class="btn ghost" :disabled="!!cmdBusy" @click="runCommand('restart')">重启前端服务</button>
        <button class="btn ghost" :disabled="!!cmdBusy" @click="runCommand('start')">启动前端服务</button>
        <button class="btn ghost" :disabled="!!cmdBusy" @click="runCommand('stop')">停止前端服务</button>
        <button class="btn ghost" @click="refreshStatus(); refreshTasks()">刷新</button>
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
        <button class="btn ghost" @click="refreshTasks()">刷新</button>
      </div>
      <div v-if="pagedTasks.length" class="table-wrap">
        <table class="table">
          <thead>
            <tr>
              <th>任务</th><th>类型</th><th>版本/动作</th><th>范围</th>
              <th>触达</th><th>未回执</th><th>成功</th><th>失败</th><th>状态</th><th>时间</th><th></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="t in pagedTasks" :key="t.id">
              <td>
                <div class="mono">{{ t.id }}</div>
                <div class="muted mono" style="max-width: 220px; overflow: hidden; text-overflow: ellipsis">
                  {{ t.type === 'web' ? pkgName(t.packageUrl) : (t.action ?? '-') }}
                </div>
              </td>
              <td><span class="badge info">{{ taskTypeText[t.type] ?? t.type }}</span></td>
              <td class="mono">{{ t.type === 'web' ? 'v' + t.version : (t.action ?? t.version) }}</td>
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
      <div v-else class="empty">暂无前端任务</div>
      <AppPagination
        v-if="filteredTasks.length"
        :page="taskPage"
        :total-pages="taskTotalPages"
        :total="filteredTasks.length"
        @change="(p: number) => (taskPage = p)"
      />
    </div>

    <AppModal :open="web.open" title="发布 web 升级包" width="720px" @close="web.open = false">
      <div class="form-item">
        <label>前端包（.zip，上传后自动做差异化分析）</label>
        <input type="file" accept=".zip" @change="onWebFile" :disabled="web.uploading" />
      </div>

      <div v-if="web.diff" class="diff-box">
        <h3>差异化分析（对比线上版本 {{ web.diff.currentVersion ?? '无' }}）</h3>
        <div class="diff-stats">
          <span class="badge ok">新增 {{ web.diff.addedCount }}</span>
          <span class="badge warn">变更 {{ web.diff.changedCount }}</span>
          <span class="badge err">删除 {{ web.diff.removedCount }}</span>
          <span class="muted">共 {{ diffTotal }} 处差异（部署时仅传输/替换变化文件）</span>
        </div>
        <details v-if="web.diff.addedCount"><summary>新增文件（{{ web.diff.addedCount }}）</summary><div class="mono filelist">{{ web.diff.added.join('\n') }}</div></details>
        <details v-if="web.diff.changedCount"><summary>变更文件（{{ web.diff.changedCount }}）</summary><div class="mono filelist">{{ web.diff.changed.join('\n') }}</div></details>
        <details v-if="web.diff.removedCount"><summary>删除文件（{{ web.diff.removedCount }}，不会被自动删除）</summary><div class="mono filelist">{{ web.diff.removed.join('\n') }}</div></details>
      </div>

      <div class="form-grid mt">
        <div class="form-item">
          <label>目标版本号（需高于线上版本）</label>
          <input v-model="web.version" placeholder="1.2.0" />
        </div>
        <div class="form-item">
          <label>包地址</label>
          <input v-model="web.packageUrl" placeholder="/packages/xxx.zip" :disabled="true" />
        </div>
        <div class="form-item">
          <label>SHA-256</label>
          <input v-model="web.sha256" class="mono" :disabled="true" />
        </div>
        <div class="form-item">
          <label>大小</label>
          <input :value="web.size ? (web.size / 1024 / 1024).toFixed(2) + ' MiB' : '-'" :disabled="true" />
        </div>
        <div class="form-item">
          <label>升级范围</label>
          <select v-model="web.scopeType">
            <option value="all">全部终端</option>
            <option value="deviceIds">指定终端</option>
            <option value="groups">分组</option>
          </select>
        </div>
        <div v-if="web.scopeType === 'deviceIds'" class="form-item">
          <label>设备 ID（逗号或换行分隔）</label>
          <textarea v-model="web.deviceIds" placeholder="SM-0001, SM-0002" />
        </div>
        <div v-if="web.scopeType === 'groups'" class="form-item">
          <label>分组名（逗号或换行分隔）</label>
          <input v-model="web.groups" list="nginx-groups" placeholder="华北区, A组" />
          <datalist id="nginx-groups"><option v-for="g in existingGroups" :key="g" :value="g" /></datalist>
        </div>
      </div>
      <div class="form-item mt">
        <label class="checkline"><input v-model="web.force" type="checkbox" /> 立即执行（忽略空闲检测，慎用）</label>
      </div>
      <template #footer>
        <button class="btn ghost" @click="web.open = false">取消</button>
        <button class="btn" :disabled="web.publishing || web.uploading || !web.version || !web.packageUrl" @click="publishWeb">
          {{ web.publishing ? '发布中...' : '发布并推送' }}
        </button>
      </template>
    </AppModal>

    <AppModal :open="cfg.open" title="更新前端配置" width="900px" @close="cfg.open = false">
      <div class="actions" style="justify-content: space-between">
        <div class="actions">
          <span v-if="cfg.source === 'none'" class="badge off">暂无基线（可直接编辑后下发）</span>
          <span v-else class="badge info">基线来源：{{ cfg.source === 'published' ? '最近下发' : '设备上报' }}</span>
          <select v-model="cfg.deviceId" @change="loadConfigBaseline(cfg.deviceId)">
            <option value="">从内置/最近下发配置开始</option>
            <option v-for="d in devices" :key="d.deviceId" :value="d.deviceId">以设备 {{ d.deviceId }} 配置为基线</option>
          </select>
        </div>
        <div class="actions">
          <button class="btn ghost small" @click="insertSnippet('    server {\n        listen 8082;\n        server_name localhost;\n        root C:/path/to/wwwroot;\n        location / { try_files $uri $uri/ /index.html; }\n    }')">插入 server 块</button>
          <button class="btn ghost small" @click="insertSnippet('    server { listen 8082; location / { root C:/path/to/wwwroot; try_files $uri $uri/ /index.html; } }')">插入精简 server</button>
        </div>
      </div>

      <textarea v-model="cfg.configText" class="conf-editor" spellcheck="false" :disabled="cfg.loading" />

      <p class="muted">
        终端会先校验配置：通过则热加载（不中断连接）；失败则保留旧配置并上报错误。
        请确保 <span class="mono">root</span> 指向前端站点目录（通常为 <span class="mono">wwwroot</span>），否则更新后页面会 404。
      </p>

      <div v-if="cfg.warnings.length" class="warn-box">
        <div v-for="(w, i) in cfg.warnings" :key="i">⚠ {{ w }}</div>
      </div>

      <div class="form-grid mt">
        <div class="form-item">
          <label>下发范围</label>
          <select v-model="cfg.scopeType">
            <option value="all">全部终端</option>
            <option value="deviceIds">指定终端</option>
            <option value="groups">分组</option>
          </select>
        </div>
        <div v-if="cfg.scopeType === 'deviceIds'" class="form-item">
          <label>设备 ID（逗号或换行分隔）</label>
          <textarea v-model="cfg.deviceIds" placeholder="SM-0001, SM-0002" />
        </div>
        <div v-if="cfg.scopeType === 'groups'" class="form-item">
          <label>分组名（逗号或换行分隔）</label>
          <input v-model="cfg.groups" list="nginx-groups" placeholder="华北区" />
        </div>
      </div>
      <template #footer>
        <button class="btn ghost" @click="cfg.open = false">取消</button>
        <button class="btn" :disabled="cfg.publishing || cfg.loading || !cfg.configText.trim()" @click="publishConfig">
          {{ cfg.publishing ? '发布中...' : '发布并推送' }}
        </button>
      </template>
    </AppModal>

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

.diff-box { margin-top: 12px; padding: 12px 14px; background: #f8fafc; border: 1px solid var(--border); border-radius: 8px; }
.diff-box h3 { margin: 0 0 10px; font-size: 13px; color: var(--text-2); }
.diff-stats { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; margin-bottom: 8px; }
.diff-box details { margin-top: 6px; }
.diff-box summary { cursor: pointer; font-size: 13px; color: var(--text-2); }
.filelist { max-height: 140px; overflow: auto; margin-top: 6px; white-space: pre-wrap; word-break: break-all; background: #fff; border: 1px solid var(--border); border-radius: 6px; padding: 8px; }

.conf-editor {
  width: 100%; min-height: 340px; margin-top: 12px; padding: 12px;
  font-family: Consolas, monospace; font-size: 12.5px; line-height: 1.5;
  border: 1px solid var(--border); border-radius: 8px; resize: vertical; background: #fcfdff; color: var(--text);
}
.conf-editor:focus { outline: none; border-color: var(--primary); }

.warn-box { margin-top: 10px; padding: 10px 12px; background: #fffbeb; border: 1px solid #fde68a; border-radius: 8px; color: var(--warn); font-size: 13px; }
</style>
