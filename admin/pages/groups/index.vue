<template>
  <div>
    <div class="page-head" style="display: flex; align-items: center; gap: 12px; margin-bottom: 16px;">
      <h1 style="margin: 0; font-size: 20px;">设备分组</h1>
      <span class="muted" style="font-size: 13px;">分组只做逻辑归属；删除分组为软删，设备记录永不删除</span>
      <span style="flex: 1"></span>
      <button class="btn" @click="createGroup">新建分组</button>
      <button class="btn ghost" @click="refreshAll">刷新</button>
    </div>

    <div class="group-layout">
      <!-- 左：分组列表 -->
      <aside class="card group-side">
        <input v-model="groupKeyword" class="input" placeholder="搜索分组" style="width: 100%; margin-bottom: 8px;" />
        <div
          v-for="g in filteredGroups"
          :key="g.name"
          class="group-item"
          :class="{ active: g.name === current }"
          @click="current = g.name"
        >
          <div class="group-item-main">
            <span class="group-name" :title="g.name">{{ g.name }}</span>
            <span class="badge" :class="g.deviceCount > 0 ? 'info' : 'off'">{{ g.deviceCount }}</span>
          </div>
          <div v-if="g.note" class="group-note" :title="g.note">{{ g.note }}</div>
          <div class="group-item-actions">
            <button class="btn ghost small" @click.stop="renameGroup(g)">改名</button>
            <button
              class="btn ghost small"
              :disabled="g.deviceCount > 0"
              :title="g.deviceCount > 0 ? '组内还有设备，不能删除' : '删除（软删）'"
              @click.stop="removeGroup(g)"
            >
              删除
            </button>
          </div>
        </div>
        <div v-if="!filteredGroups.length" class="muted" style="padding: 14px; font-size: 13px;">
          {{ groups.length ? '没有匹配的分组' : '还没有分组' }}
        </div>
      </aside>

      <!-- 右：分组内设备 -->
      <section class="card group-main">
        <div class="group-main-head">
          <div class="group-main-title">
            <template v-if="current">
              <strong>{{ current }}</strong>
              <span class="muted">{{ devices.length }} 台设备</span>
            </template>
            <strong v-else class="muted">未选择分组</strong>
          </div>
          <div style="display: flex; gap: 8px; align-items: center;">
            <input v-model="deviceKeyword" class="input" placeholder="按设备 ID / 名称搜索" style="width: 220px;" />
            <button class="btn ghost small" :disabled="!current" @click="openAdd">添加设备</button>
          </div>
        </div>

        <div class="group-table-wrap" v-if="current">
          <table class="group-table">
            <thead>
              <tr>
                <th style="text-align: left;">名称</th>
                <th style="text-align: left;">设备 ID</th>
                <th style="text-align: left;">版本</th>
                <th style="text-align: left;">状态</th>
                <th style="text-align: left;">所属分组</th>
                <th style="text-align: left;">最近上报</th>
                <th style="text-align: right;">操作</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="d in devices" :key="d.deviceId">
                <td>
                  <span v-if="d.deletedAt" class="badge off" style="margin-right: 6px;">已删除</span>
                  {{ deviceLabel(d) }}
                </td>
                <td class="mono">{{ d.deviceId }}</td>
                <td class="mono">{{ d.appVersion || '-' }}</td>
                <td><span class="badge" :class="d.online ? 'ok' : 'off'">{{ d.online ? '在线' : '离线' }}</span></td>
                <td>
                  <span v-for="gname in (d.groups ?? [])" :key="gname" class="badge info" style="margin-right: 4px;">{{ gname }}</span>
                  <span v-if="!(d.groups ?? []).length" class="muted">-</span>
                </td>
                <td class="muted">{{ fmtTime(d.lastSeen) }}</td>
                <td style="text-align: right; white-space: nowrap;">
                  <NuxtLink :to="`/devices/${d.deviceId}`" style="color: var(--primary); margin-right: 10px;">详情</NuxtLink>
                  <button class="btn ghost small" @click="clearGroups(d)">清空分组</button>
                </td>
              </tr>
              <tr v-if="!devices.length">
                <td colspan="7" class="muted" style="padding: 22px;">该分组暂无设备，点右上「添加设备」开始</td>
              </tr>
            </tbody>
          </table>
        </div>
        <div v-else class="group-empty">左侧选择或新建一个分组</div>
      </section>
    </div>

    <!-- 添加设备 -->
    <div v-if="addOpen" class="modal" style="position: fixed; inset: 0; background: rgba(0,0,0,.45); display: flex; align-items: center; justify-content: center; z-index: 50;" @click.self="addOpen = false">
      <div class="card" style="width: 560px; max-height: 70vh; display: flex; flex-direction: column; padding: 16px;">
        <h3 style="margin: 0 0 10px; font-size: 15px;">添加设备到「{{ current }}」</h3>
        <input v-model="addKeyword" placeholder="按设备 ID 搜索" style="margin-bottom: 10px;" />
        <div style="overflow: auto; flex: 1; border: 1px solid rgba(128,128,128,.25); border-radius: 8px;">
          <label
            v-for="d in candidates"
            :key="d.deviceId"
            style="display: flex; align-items: center; gap: 8px; padding: 8px 10px; border-bottom: 1px solid rgba(128,128,128,.12); cursor: pointer;"
          >
            <input type="checkbox" :value="d.deviceId" v-model="addSelected" />
            <span style="font-family: ui-monospace, monospace; font-size: 12px;">{{ d.deviceId }}</span>
            <span style="flex: 1"></span>
            <span class="muted" style="font-size: 12px;">{{ d.group || '未分组' }}</span>
          </label>
          <div v-if="!candidates.length" class="muted" style="padding: 12px; font-size: 13px;">没有可添加的设备</div>
        </div>
        <div style="display: flex; justify-content: flex-end; gap: 8px; margin-top: 12px;">
          <button class="btn ghost" @click="addOpen = false">取消</button>
          <button class="btn" :disabled="!addSelected.length" @click="confirmAdd">加入（{{ addSelected.length }}）</button>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
useHead({ title: '设备分组' })

const { notify } = useToast()
// 显式取注入了鉴权头的 api 函数：新页面在部分构建下拿不到 $api 的自动导入（曾导致 500 "undefined"）
const api = (useNuxtApp() as any).$api as any

const { data: groupsData, refresh: refreshGroups } = await useFetch<any>('/api/admin/groups', { default: () => null, $fetch: api })
const { data: devicesData, refresh: refreshDevices } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: api })

const groups = computed<any[]>(() => groupsData.value?.data?.groups ?? [])
const allDevices = computed<any[]>(() => devicesData.value?.data?.devices ?? [])

const current = ref('')
const groupKeyword = ref('')
const deviceKeyword = ref('')

const filteredGroups = computed(() => {
  const kw = groupKeyword.value.trim().toLowerCase()
  return groups.value.filter((g: any) => !kw || g.name.toLowerCase().includes(kw) || String(g.note || '').toLowerCase().includes(kw))
})

function deviceLabel(d: any) {
  return d.deviceName || d.deviceId || '未命名'
}

const devices = computed(() => {
  const kw = deviceKeyword.value.trim().toLowerCase()
  return allDevices.value
    .filter((d: any) => (d.groups ?? []).includes(current.value))
    .filter((d: any) => !kw || String(d.deviceId).toLowerCase().includes(kw) || String(d.deviceName || '').toLowerCase().includes(kw))
})

const addOpen = ref(false)
const addKeyword = ref('')
const addSelected = ref<string[]>([])
const addGroups = ref<string[]>([])

/** 多对多：一台设备可同时属于多个分组（第一个作为"主分组"） */
async function applyGroups(deviceId: string, gs: string[], tip = '') {
  try {
    await api('/api/admin/groups/members', { method: 'POST', body: { deviceId, groups: gs } })
    notify(tip || (gs.length ? `已设置分组：${gs.join('、')}` : '已移出所有分组'))
    await refreshAll()
  } catch (e: any) { notify(errMsg(e), false) }
}

async function clearGroups(d: any) {
  if (!window.confirm(`把设备「${d.deviceId}」移出所有分组？\n（只清空归属，不删除设备记录）`)) return
  await applyGroups(d.deviceId, [])
}

const candidates = computed(() => {
  const kw = addKeyword.value.trim().toLowerCase()
  return allDevices.value.filter((d: any) => !kw || String(d.deviceId).toLowerCase().includes(kw))
})

function fmtTime(v: any) {
  if (!v) return '-'
  return new Date(v).toLocaleString('zh-CN', { hour12: false })
}

function errMsg(e: any) {
  return e?.data?.message ?? e?.data?.data?.message ?? e?.message ?? '操作失败'
}

async function refreshAll() {
  await Promise.all([refreshGroups(), refreshDevices()])
}

async function createGroup() {
  const name = window.prompt('分组名称（最多 40 字）')?.trim()
  if (!name) return
  try {
    await api(`/api/admin/groups`, { method: 'POST', body: { name } })
    notify('分组已创建')
    await refreshAll()
    current.value = name
  } catch (e) { notify(errMsg(e), false) }
}

async function renameGroup(g: any) {
  const name = window.prompt('新的分组名称（会同步更新组内设备的归属）', g.name)?.trim()
  if (!name || name === g.name) return
  try {
    const r: any = await api(`/api/admin/groups/${encodeURIComponent(g.name)}`, { method: 'PATCH', body: { name } })
    notify(`已改名，同步更新 ${r?.data?.renamedDevices ?? 0} 台设备`)
    if (current.value === g.name) current.value = name
    await refreshAll()
  } catch (e) { notify(errMsg(e), false) }
}

async function removeGroup(g: any) {
  if (g.deviceCount > 0) { notify(`分组内还有 ${g.deviceCount} 台设备，请先移出`, false); return }
  if (!window.confirm(`确认删除分组「${g.name}」？\n（软删除，不会删除任何设备）`)) return
  try {
    await api(`/api/admin/groups/${encodeURIComponent(g.name)}`, { method: 'DELETE' })
    notify('分组已删除（软删）')
    if (current.value === g.name) current.value = ''
    await refreshAll()
  } catch (e) { notify(errMsg(e), false) }
}

function openAdd() {
  addKeyword.value = ''
  addSelected.value = []
  addGroups.value = current.value ? [current.value] : []
  addOpen.value = true
}

async function confirmAdd() {
  if (!addSelected.value.length) return
  try {
    for (const id of addSelected.value) {
      // 合并目标分组与已有分组（不覆盖其它组的归属）
      const existing = (allDevices.value.find((d: any) => d.deviceId === id)?.groups ?? []) as string[]
      const merged = Array.from(new Set([...existing, ...addGroups.value]))
      await api('/api/admin/groups/members', { method: 'POST', body: { deviceId: id, groups: merged } })
    }
    notify(`已更新 ${addSelected.value.length} 台设备的分组`)
    addOpen.value = false
    await refreshAll()
  } catch (e: any) { notify(errMsg(e), false) }
}

</script>

<style scoped>
/* 两栏撑满可用高度，各自独立滚动，避免右侧大片留白 */
.group-layout {
  display: grid;
  grid-template-columns: 280px minmax(0, 1fr);
  gap: 16px;
  align-items: stretch;
  height: calc(100vh - 150px);
  min-height: 420px;
}
.group-side { overflow: auto; padding: 10px; }
.group-item {
  position: relative; padding: 10px 12px; border-radius: 8px;
  cursor: pointer; border: 1px solid transparent;
  transition: background .12s ease, border-color .12s ease;
}
.group-item:hover { background: rgba(127,127,127,.08); }
.group-item.active { background: rgba(56,139,253,.12); border-color: rgba(56,139,253,.45); }
.group-item.active::before {
  content: ''; position: absolute; left: 0; top: 10px; bottom: 10px; width: 3px;
  border-radius: 3px; background: var(--primary, #388bfd);
}
.group-item-main { display: flex; align-items: center; gap: 8px; }
.group-name { font-size: 14px; font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.group-note { font-size: 12px; color: var(--muted, #94a3b8); margin-top: 2px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
/* 操作按钮默认弱化，悬停该行才显形 */
.group-item-actions { display: flex; gap: 6px; margin-top: 8px; opacity: 0; transition: opacity .12s ease; }
.group-item:hover .group-item-actions,
.group-item.active .group-item-actions { opacity: 1; }
.group-main { display: flex; flex-direction: column; min-width: 0; padding: 14px 16px; }
.group-main-head { display: flex; align-items: center; gap: 12px; padding-bottom: 12px; border-bottom: 1px solid rgba(127,127,127,.18); }
.group-main-title { display: flex; align-items: baseline; gap: 10px; flex: 1; min-width: 0; }
.group-table-wrap { flex: 1; overflow: auto; }
.group-table { width: 100%; border-collapse: collapse; }
.group-table th {
  position: sticky; top: 0; background: var(--bg, #fff);
  font-weight: 600; font-size: 13px; color: var(--muted, #94a3b8);
  padding: 10px; border-bottom: 1px solid rgba(127,127,127,.22);
}
.group-table td { padding: 11px 10px; border-bottom: 1px solid rgba(127,127,127,.12); }
.group-table tbody tr:hover { background: rgba(127,127,127,.06); }
.group-empty { flex: 1; display: flex; align-items: center; justify-content: center; color: var(--muted, #94a3b8); }
</style>
