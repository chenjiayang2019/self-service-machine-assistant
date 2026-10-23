<script setup lang="ts">
definePageMeta({ keepalive: true , help: '全部注册终端及其实时状态。勾选设备后可批量分组，或直接下发升级任务与 nginx 命令（终端空闲时执行）。'})
import { deviceLabel, fmtAgo, fmtTime } from '~/composables/useFormat'
import { errText } from '~/composables/useApi'

const { $api } = useNuxtApp()
const showDeleted = ref(false)
const { data, refresh } = await useFetch<any>('/api/admin/devices', {
  default: () => null,
  $fetch: $api,
  query: () => ({ includeDeleted: showDeleted.value ? '1' : '' }),
  watch: [showDeleted]
})
const { data: tasksData } = await useFetch<any>('/api/admin/upgrade/tasks', { default: () => null, $fetch: $api })

useHead({ title: '设备台账 - 自助机后台管理系统' })

const { notify } = useToast()
const { confirm } = useConfirm()

// ---------- 远程截屏（单台下发，立即执行不过空闲门控） ----------
const screenshotBusy = reactive(new Set<string>())
async function sendScreenshot(d: any) {
  if (screenshotBusy.has(d.deviceId)) return
  screenshotBusy.add(d.deviceId)
  try
  {
    var r: any = await $api('/api/admin/system/publish-command', {
      method: 'POST',
      body: { action: 'screenshot', scopeType: 'deviceIds', deviceIds: [d.deviceId] }
    })
    if (r.code !== 0) throw new Error(r.message || '下发失败')
    notify(`已向「${d.deviceName || d.deviceId}」下发截屏指令，稍后在设备详情页查看`)
  }
  catch (e: any)
  {
    notify(e?.data?.message ?? e?.message ?? '截屏指令下发失败', false)
  }
  finally
  {
    screenshotBusy.delete(d.deviceId)
  }
}

const PAGE_SIZE = 20

const all = computed<any[]>(() => data.value?.data?.devices ?? [])
const groups = computed(() => Array.from(new Set(all.value.flatMap((d: any) => d.groups ?? []).filter(Boolean))).sort())

// ---------- 搜索 / 筛选 / 排序 / 分页 ----------
const keyword = ref('')
const onlineFilter = ref('')
const groupFilter = ref('')
const sortBy = ref('lastSeen')
const page = ref(1)

const filtered = computed(() => {
  const kw = keyword.value.trim().toLowerCase()
  const list = all.value.filter(d => {
    if (onlineFilter.value === 'online' && !d.online) return false
    if (onlineFilter.value === 'offline' && d.online) return false
    if (groupFilter.value && !(d.groups ?? []).includes(groupFilter.value)) return false
    if (kw && !`${d.deviceId} ${d.deviceName ?? ''} ${(d.groups ?? []).join(' ')}`.toLowerCase().includes(kw)) return false
    return true
  })
  return list.slice().sort((a, b) => {
    if (sortBy.value === 'name') return deviceLabel(a).localeCompare(deviceLabel(b), 'zh-Hans-CN')
    if (sortBy.value === 'group') return (a.group ?? '').localeCompare(b.group ?? '', 'zh-Hans-CN')
    if (sortBy.value === 'reports') return (b.reportCount ?? 0) - (a.reportCount ?? 0)
    return new Date(b.lastSeen).getTime() - new Date(a.lastSeen).getTime()
  })
})

const totalPages = computed(() => Math.max(1, Math.ceil(filtered.value.length / PAGE_SIZE)))
const paged = computed(() => filtered.value.slice((page.value - 1) * PAGE_SIZE, page.value * PAGE_SIZE))

watch([keyword, onlineFilter, groupFilter, sortBy], () => { page.value = 1 })
watch(totalPages, t => { if (page.value > t) page.value = t })

// ---------- 选择（交给 el-table 托管：row-key + reserve-selection 让跨页勾选不丢） ----------
const tableRef = ref<any>(null)
const selected = ref<Set<string>>(new Set())
function onSelectionChange(rows: any[]) {
  selected.value = new Set(rows.map((r: any) => r.deviceId))
}
function clearSelection() {
  tableRef.value?.clearSelection?.()
  selected.value = new Set()
}

// ---------- 批量分组 ----------
const groupDraft = ref('')
const bulkBusy = ref(false)

// 单台设备的逻辑删除 / 恢复（与批量共用同一接口，只改 deleted_at）
async function softDeleteOne(d: any) {
  const ok = await confirm(
    `将设备「${d.deviceId}」标记为已删除？\n（逻辑删除：不删数据、不删上报历史，随时可恢复）`,
    '逻辑删除设备'
  )
  if (!ok) return
  if (d.group) notify(`提示：该设备仍属于分组「${d.group}」，如需隐藏请先移出分组`, false)
  await applyDeviceDelete([d.deviceId], false)
}

async function restoreOne(d: any) {
  await applyDeviceDelete([d.deviceId], true)
}

async function applyDeviceDelete(ids: string[], restore: boolean) {
  try {
    const r: any = await $api('/api/admin/devices/bulk-delete', { method: 'POST', body: { deviceIds: ids, restore } })
    if (r.code !== 0) throw new Error(r.message || '操作失败')
    notify(`${restore ? '已恢复' : '已逻辑删除'} ${r?.data?.updated ?? ids.length} 台设备`)
    await refresh()
  } catch (e: any) {
    notify(errText(e, '操作失败'), false)
  }
}

async function bulkSoftDelete(restore: boolean) {
  const ids = [...selected.value]
  if (!ids.length) { notify('请先勾选设备', false); return }
  if (!restore) {
    const ok = await confirm(
      `将所选 ${ids.length} 台设备标记为已删除？\n（逻辑删除：不删数据、不删上报历史，随时可恢复）`,
      '批量逻辑删除'
    )
    if (!ok) return
  }
  bulkBusy.value = true
  try {
    const r: any = await $api('/api/admin/devices/bulk-delete', { method: 'POST', body: { deviceIds: ids, restore } })
    if (r.code !== 0) throw new Error(r.message || '操作失败')
    notify(`${restore ? '已恢复' : '已逻辑删除'} ${r?.data?.updated ?? ids.length} 台设备`)
    clearSelection()
    await refresh()
  } catch (e: any) {
    notify(errText(e, '操作失败'), false)
  } finally {
    bulkBusy.value = false
  }
}

async function applyBulkGroup(group: string) {
  const ids = [...selected.value]
  if (!ids.length) { notify('请先勾选设备', false); return }
  bulkBusy.value = true
  try {
    const r: any = await $api('/api/admin/devices/bulk-group', {
      method: 'POST',
      body: { deviceIds: ids, group }
    })
    if (r.code !== 0) throw new Error(r.message || '批量设置失败')
    notify(`已更新 ${r?.data?.updated ?? ids.length} 台设备的分组`)
    clearSelection()
    await refresh()
  } catch (e: any) {
    notify(errText(e, '批量设置失败'), false)
  } finally {
    bulkBusy.value = false
  }
}

// ---------- nginx 命令下发 ----------
const actionLabels: Record<string, string> = {
  reload: '热加载配置',
  restart: '重启 nginx',
  start: '启动 nginx',
  stop: '停止 nginx'
}
const cmdBusy = ref('')

async function runNginxCommand(action: string) {
  const ids = [...selected.value]
  if (!ids.length) { notify('请先勾选设备', false); return }
  if (action === 'stop' || action === 'restart') {
    const ok = await confirm(
      `确定对所选 ${ids.length} 台设备下发「${actionLabels[action]}」吗？\n该操作在终端空闲时执行，可能造成短时服务不可用。`,
      '下发前端命令'
    )
    if (!ok) return
  }
  cmdBusy.value = action
  try {
    const r: any = await $api('/api/admin/nginx/publish-command', {
      method: 'POST',
      body: { action, scopeType: 'deviceIds', deviceIds: ids }
    })
    if (r.code !== 0) throw new Error(r.message || '下发失败')
    notify(`已向 ${ids.length} 台设备下发「${actionLabels[action]}」`)
    clearSelection()
  } catch (e: any) {
    notify(errText(e, '下发失败'), false)
  } finally {
    cmdBusy.value = ''
  }
}

// ---------- 升级任务下发 ----------
const activeTasks = computed<any[]>(() =>
  (tasksData.value?.data?.tasks ?? []).filter((t: any) => t.status === 'active')
)
const targetTaskId = ref('')
const upBusy = ref(false)

async function publishUpgrade() {
  const ids = [...selected.value]
  if (!ids.length) { notify('请先勾选设备', false); return }
  const task = activeTasks.value.find(t => t.id === targetTaskId.value)
  if (!task) { notify('请先选择要下发的升级任务', false); return }

  upBusy.value = true
  try {
    const r: any = await $api('/api/admin/upgrade/publish', {
      method: 'POST',
      body: {
        version: task.version,
        packageUrl: task.packageUrl,
        sha256: task.sha256,
        size: task.size,
        forceUpgrade: !!task.forceUpgrade,
        scopeType: 'deviceIds',
        deviceIds: ids
      }
    })
    if (r.code !== 0) throw new Error(r.message || '下发失败')
    notify(`已向 ${ids.length} 台设备下发升级任务 v${task.version}`)
    clearSelection()
  } catch (e: any) {
    notify(errText(e, '下发失败'), false)
  } finally {
    upBusy.value = false
  }
}
</script>

<template>
  <div>

    <div class="toolbar">
      <el-input v-model="keyword" placeholder="搜索 名称 / 设备 ID / 分组" clearable style="width: 240px" />
      <el-select v-model="onlineFilter" placeholder="全部状态" style="width: 120px">
        <el-option value="" label="全部状态" />
        <el-option value="online" label="在线" />
        <el-option value="offline" label="离线" />
      </el-select>
      <el-select v-model="groupFilter" placeholder="全部分组" style="width: 140px">
        <el-option value="" label="全部分组" />
        <el-option v-for="g in groups" :key="g" :value="g" :label="g" />
      </el-select>
      <el-select v-model="sortBy" style="width: 140px">
        <el-option value="lastSeen" label="按最近上报" />
        <el-option value="name" label="按名称" />
        <el-option value="group" label="按分组" />
        <el-option value="reports" label="按上报条数" />
      </el-select>
      <el-button @click="refresh()">刷新</el-button>
      <span style="flex: 1"></span>
      <el-checkbox v-model="showDeleted">显示已删除</el-checkbox>
      <span class="muted">共 {{ filtered.length }} / {{ all.length }} 台</span>
    </div>

    <div v-if="selected.size" class="bulk-bar">
      <span>已选 <b>{{ selected.size }}</b> 台</span>
      <el-input v-model="groupDraft" placeholder="分组名，如：华北区" style="width: 180px" />
      <el-button :disabled="bulkBusy" @click="applyBulkGroup(groupDraft)">归入该分组</el-button>
      <el-button :disabled="bulkBusy" @click="applyBulkGroup('')">移出分组</el-button>

      <el-divider direction="vertical" />

      <el-button :disabled="bulkBusy" @click="bulkSoftDelete(false)">逻辑删除</el-button>
      <el-button :disabled="bulkBusy" @click="bulkSoftDelete(true)">恢复</el-button>

      <el-divider direction="vertical" />

      <span class="muted">nginx：</span>
      <el-button
        v-for="(label, action) in actionLabels"
        :key="action"
        :disabled="!!cmdBusy"
        @click="runNginxCommand(action)"
      >{{ label }}</el-button>

      <el-divider direction="vertical" />

      <span class="muted">升级：</span>
      <el-select
        v-model="targetTaskId"
        :disabled="!activeTasks.length"
        :placeholder="activeTasks.length ? '选择升级任务' : '暂无进行中的升级任务'"
        style="width: 200px"
      >
        <el-option v-for="t in activeTasks" :key="t.id" :value="t.id" :label="`v${t.version} · ${t.id}`" />
      </el-select>
      <el-button type="primary" :disabled="upBusy || !targetTaskId" :loading="upBusy" @click="publishUpgrade">
        下发升级
      </el-button>

      <el-button link @click="clearSelection">清空选择</el-button>
    </div>

    <el-card shadow="never">
      <el-table
        v-if="all.length"
        ref="tableRef"
        :data="paged"
        row-key="deviceId"
        style="width: 100%"
        scrollbar-always-on
        @selection-change="onSelectionChange"
      >
        <el-table-column type="selection" width="44" reserve-selection />
        <el-table-column label="名称" min-width="120" show-overflow-tooltip>
          <template #default="{ row: d }">
            {{ deviceLabel(d) }}
            <el-tag v-if="d.deletedAt" size="small" type="info" style="margin-left: 6px;">已删除</el-tag>
          </template>
        </el-table-column>
        <!-- 设备 ID 是 38 位机器码：单行省略 + 悬浮看全文，否则会折成三行把表格撑高 -->
        <el-table-column label="设备 ID" min-width="200" show-overflow-tooltip>
          <template #default="{ row: d }"><span class="mono">{{ d.deviceId }}</span></template>
        </el-table-column>
        <el-table-column label="在线" width="80">
          <template #default="{ row: d }">
            <el-tag size="small" effect="plain" :type="d.online ? 'success' : 'info'">
              {{ d.online ? '在线' : '离线' }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="版本" width="80">
          <template #default="{ row: d }"><span class="mono">v{{ d.appVersion || '-' }}</span></template>
        </el-table-column>
        <el-table-column label="分组" min-width="130" show-overflow-tooltip>
          <template #default="{ row: d }">
            <el-tag v-for="g in (d.groups ?? [])" :key="g" size="small" style="margin-right: 4px;">{{ g }}</el-tag>
            <span v-if="!(d.groups ?? []).length" class="muted">-</span>
          </template>
        </el-table-column>
        <!-- 「首次接入」已移到设备详情页：列表里 10 列放不下（合计 1304 > 容器 1134，
             固定右侧的操作列会把尾部两列压住，上报条数整列不可见），而列表更需要看「最近上报」 -->
        <el-table-column label="最近上报" width="110">
          <template #default="{ row: d }">
            <span class="muted" :title="fmtTime(d.lastSeen)">{{ fmtAgo(d.lastSeen) }}</span>
          </template>
        </el-table-column>
        <el-table-column prop="reportCount" label="上报条数" width="90" />
        <el-table-column label="操作" width="190" fixed="right">
          <template #default="{ row: d }">
            <NuxtLink :to="`/devices/${d.deviceId}`" style="color: var(--primary); margin-right: 8px;">详情</NuxtLink>
            <el-button v-if="!d.deletedAt" link type="primary" size="small"
                       :loading="screenshotBusy.has(d.deviceId)"
                       @click="sendScreenshot(d)">截屏</el-button>
            <el-button v-if="!d.deletedAt" link type="danger" size="small" @click="softDeleteOne(d)">逻辑删除</el-button>
            <el-button v-else link type="primary" size="small" @click="restoreOne(d)">恢复</el-button>
          </template>
        </el-table-column>
      </el-table>
      <div v-else class="empty">暂无设备接入</div>
      <div v-if="all.length && !filtered.length" class="empty">没有符合筛选条件的设备</div>

      <el-pagination
        v-if="filtered.length > PAGE_SIZE"
        v-model:current-page="page"
        :page-size="PAGE_SIZE"
        :total="filtered.length"
        layout="total, prev, pager, next"
        style="margin-top: 14px; justify-content: flex-end"
      />
    </el-card>
  </div>
</template>

<style scoped>
.bulk-bar {
  display: flex; align-items: center; gap: 10px; flex-wrap: wrap;
  margin-bottom: 14px; padding: 12px 16px;
  background: var(--card); border: 1px solid var(--border); border-radius: 10px;
}
.bulk-bar .input {
  padding: 7px 10px; border: 1px solid var(--border); border-radius: 8px;
  background: #fff; color: var(--text); font-size: 13px; min-width: 180px;
}
.bulk-bar .sep { width: 1px; height: 20px; background: var(--border); }
</style>
