<script setup lang="ts">
definePageMeta({ keepalive: true , help: '全部注册终端及其实时状态。勾选设备后可批量分组，或直接下发升级任务与 nginx 命令（终端空闲时执行）。'})
import { deviceLabel, fmtAgo, fmtTime } from '~/composables/useFormat'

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

const { toast, notify } = useToast()
const errText = (err: any, fallback: string) => err?.data?.message ?? err?.message ?? fallback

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

// ---------- 选择 ----------
const selected = ref<Set<string>>(new Set())
const visibleIds = computed(() => paged.value.map(d => d.deviceId))
const allSelected = computed({
  get: () => visibleIds.value.length > 0 && visibleIds.value.every(id => selected.value.has(id)),
  set: (v: boolean) => {
    const s = new Set(selected.value)
    visibleIds.value.forEach(id => { v ? s.add(id) : s.delete(id) })
    selected.value = s
  }
})
function toggle(id: string) {
  const s = new Set(selected.value)
  s.has(id) ? s.delete(id) : s.add(id)
  selected.value = s
}
const clearSelection = () => { selected.value = new Set() }

// ---------- 批量分组 ----------
const groupDraft = ref('')
const bulkBusy = ref(false)

// 单台设备的逻辑删除 / 恢复（与批量共用同一接口，只改 deleted_at）
async function softDeleteOne(d: any) {
  if (!window.confirm(`将设备「${d.deviceId}」标记为已删除？\n（逻辑删除：不删数据、不删上报历史，随时可恢复）`)) return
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
    notify(e?.data?.message ?? e?.message ?? '操作失败', false)
  }
}

async function bulkSoftDelete(restore: boolean) {
  const ids = [...selected.value]
  if (!ids.length) { notify('请先勾选设备', false); return }
  if (!restore && !window.confirm(`将所选 ${ids.length} 台设备标记为已删除？\n（逻辑删除：不删数据、不删上报历史，随时可恢复）`)) return
  bulkBusy.value = true
  try {
    const r: any = await $api('/api/admin/devices/bulk-delete', { method: 'POST', body: { deviceIds: ids, restore } })
    if (r.code !== 0) throw new Error(r.message || '操作失败')
    notify(`${restore ? '已恢复' : '已逻辑删除'} ${r?.data?.updated ?? ids.length} 台设备`)
    selected.value = new Set()
    await refresh()
  } catch (e: any) {
    notify(e?.data?.message ?? e?.message ?? '操作失败', false)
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
  if ((action === 'stop' || action === 'restart')
    && !window.confirm(`确定对所选 ${ids.length} 台设备下发「${actionLabels[action]}」吗？该操作在终端空闲时执行，可能造成短时服务不可用。`)) {
    return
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
      <input v-model="keyword" placeholder="搜索 名称 / 设备 ID / 分组" />
      <select v-model="onlineFilter">
        <option value="">全部状态</option>
        <option value="online">在线</option>
        <option value="offline">离线</option>
      </select>
      <select v-model="groupFilter">
        <option value="">全部分组</option>
        <option v-for="g in groups" :key="g" :value="g">{{ g }}</option>
      </select>
      <select v-model="sortBy">
        <option value="lastSeen">按最近上报</option>
        <option value="name">按名称</option>
        <option value="group">按分组</option>
        <option value="reports">按上报条数</option>
      </select>
      <button class="btn ghost" @click="refresh()">刷新</button>
      <span class="spacer" />
      <label class="muted" style="display: flex; align-items: center; gap: 6px; margin-right: 10px;">
        <input v-model="showDeleted" type="checkbox" /> 显示已删除
      </label>
      <span class="muted">共 {{ filtered.length }} / {{ all.length }} 台</span>
    </div>

    <div v-if="selected.size" class="bulk-bar">
      <span>已选 <b>{{ selected.size }}</b> 台</span>
      <input v-model="groupDraft" class="input" placeholder="分组名，如：华北区" />
      <button class="btn" :disabled="bulkBusy" @click="applyBulkGroup(groupDraft)">归入该分组</button>
      <button class="btn ghost" :disabled="bulkBusy" @click="applyBulkGroup('')">移出分组</button>

      <span class="sep" />

      <button class="btn ghost" :disabled="bulkBusy" @click="bulkSoftDelete(false)">逻辑删除</button>
      <button class="btn ghost" :disabled="bulkBusy" @click="bulkSoftDelete(true)">恢复</button>

      <span class="sep" />

      <span class="muted">nginx：</span>
      <button
        v-for="(label, action) in actionLabels"
        :key="action"
        class="btn ghost"
        :disabled="!!cmdBusy"
        @click="runNginxCommand(action)"
      >{{ label }}</button>

      <span class="sep" />

      <span class="muted">升级：</span>
      <select v-model="targetTaskId" class="input" :disabled="!activeTasks.length">
        <option value="">{{ activeTasks.length ? '选择升级任务…' : '暂无进行中的升级任务' }}</option>
        <option v-for="t in activeTasks" :key="t.id" :value="t.id">v{{ t.version }} · {{ t.id }}</option>
      </select>
      <button class="btn" :disabled="upBusy || !targetTaskId" @click="publishUpgrade">
        {{ upBusy ? '下发中…' : '下发升级' }}
      </button>

      <button class="btn ghost" @click="clearSelection">清空选择</button>
    </div>

    <div class="card">
      <div v-if="all.length" class="table-wrap">
        <table class="table">
          <thead>
            <tr>
              <th><input type="checkbox" v-model="allSelected" /></th>
              <th>名称</th><th>设备 ID</th><th>在线</th><th>版本</th><th>分组</th>
              <th>首次接入</th><th>最近上报</th><th>上报条数</th><th></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="d in paged" :key="d.deviceId">
              <td><input type="checkbox" :checked="selected.has(d.deviceId)" @change="toggle(d.deviceId)" /></td>
              <td>
                {{ deviceLabel(d) }}
                <span v-if="d.deletedAt" class="badge off" style="margin-left: 6px;">已删除</span>
              </td>
              <td class="mono">{{ d.deviceId }}</td>
              <td><StatusBadge :status="d.online ? 'online' : 'offline'" :label="d.online ? '在线' : '离线'" /></td>
              <td class="mono">v{{ d.appVersion || '-' }}</td>
              <td>
                <span v-for="g in (d.groups ?? [])" :key="g" class="badge info" style="margin-right: 4px;">{{ g }}</span>
                <span v-if="!(d.groups ?? []).length" class="muted">-</span>
              </td>
              <td class="muted">{{ fmtTime(d.firstSeen) }}</td>
              <td class="muted" :title="fmtTime(d.lastSeen)">{{ fmtAgo(d.lastSeen) }}</td>
              <td>{{ d.reportCount }}</td>
              <td style="white-space: nowrap;">
                <NuxtLink :to="`/devices/${d.deviceId}`" style="color: var(--primary)">详情</NuxtLink>
                <button v-if="!d.deletedAt" class="btn ghost small" style="margin-left: 8px;" @click="softDeleteOne(d)">逻辑删除</button>
                <button v-else class="btn ghost small" style="margin-left: 8px;" @click="restoreOne(d)">恢复</button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="empty">暂无设备接入</div>
      <div v-if="all.length && !filtered.length" class="empty">没有符合筛选条件的设备</div>

      <AppPagination
        v-if="filtered.length > PAGE_SIZE"
        :page="page"
        :total-pages="totalPages"
        :total="filtered.length"
        @change="p => (page = p)"
      />
    </div>

    <AppToast :text="toast.text" :ok="toast.ok" />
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
