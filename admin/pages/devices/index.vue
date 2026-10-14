<script setup lang="ts">
const { $api } = useNuxtApp()
const { data, refresh } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: $api })

useHead({ title: '设备台账 - 自助机后台管理系统' })

const selected = ref<Set<string>>(new Set())
const allIds = computed(() => (data.value?.data?.devices ?? []).map((d: any) => d.deviceId))
const allSelected = computed({
  get: () => allIds.value.length > 0 && allIds.value.every(id => selected.value.has(id)),
  set: (v: boolean) => {
    selected.value = new Set(v ? allIds.value : [])
  }
})
function toggle(id: string) {
  const s = new Set(selected.value)
  s.has(id) ? s.delete(id) : s.add(id)
  selected.value = s
}

const groupDraft = ref('')
const bulkMsg = ref('')
const bulkBusy = ref(false)
async function applyBulk(group: string) {
  const ids = [...selected.value]
  if (!ids.length) { bulkMsg.value = '请先勾选设备'; return }
  bulkBusy.value = true
  bulkMsg.value = ''
  try {
    const r: any = await $api('/api/admin/devices/bulk-group', {
      method: 'POST',
      body: { deviceIds: ids, group }
    })
    bulkMsg.value = `已更新 ${r?.data?.updated ?? ids.length} 台`
    selected.value = new Set()
    refresh()
  } catch (e: any) {
    bulkMsg.value = e?.data?.message || '批量设置失败'
  } finally {
    bulkBusy.value = false
  }
}
</script>

<template>
  <div>
    <h1 class="page-title">设备台账</h1>
    <p class="page-sub">全部注册终端及其实时状态。勾选后可批量归入/移出分组，分组用于「升级发布」按组推送。</p>

    <div v-if="selected.size" class="bulk-bar">
      <span>已选 <b>{{ selected.size }}</b> 台</span>
      <input v-model="groupDraft" class="input" placeholder="分组名，如：华北区" />
      <button class="btn" :disabled="bulkBusy" @click="applyBulk(groupDraft)">归入该分组</button>
      <button class="btn ghost" :disabled="bulkBusy" @click="applyBulk('')">移出分组</button>
      <span v-if="bulkMsg" class="msg">{{ bulkMsg }}</span>
    </div>

    <div class="card">
      <table v-if="(data?.data?.devices ?? []).length" class="table">
        <thead>
          <tr>
            <th><input type="checkbox" v-model="allSelected" /></th>
            <th>设备 ID</th><th>在线</th><th>版本</th><th>分组</th>
            <th>首次接入</th><th>最近上报</th><th>上报条数</th><th></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="d in data.data.devices" :key="d.deviceId">
            <td><input type="checkbox" :checked="selected.has(d.deviceId)" @change="toggle(d.deviceId)" /></td>
            <td class="mono">{{ d.deviceId }}</td>
            <td><span class="badge" :class="d.online ? 'ok' : 'off'">{{ d.online ? '在线' : '离线' }}</span></td>
            <td class="mono">v{{ d.appVersion || '-' }}</td>
            <td>{{ d.group || '-' }}</td>
            <td class="muted">{{ new Date(d.firstSeen).toLocaleString() }}</td>
            <td class="muted">{{ new Date(d.lastSeen).toLocaleString() }}</td>
            <td>{{ d.reportCount }}</td>
            <td><NuxtLink :to="`/devices/${d.deviceId}`" style="color: var(--primary)">详情</NuxtLink></td>
          </tr>
        </tbody>
      </table>
      <div v-else class="empty">暂无设备</div>
    </div>
  </div>
</template>

<style scoped>
.bulk-bar { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; margin-bottom: 14px; padding: 12px 16px; background: var(--bg); border: 1px solid var(--border); border-radius: 10px; }
.bulk-bar .input { padding: 7px 10px; border: 1px solid var(--border); border-radius: 8px; background: var(--bg); color: var(--text); min-width: 200px; }
.btn { padding: 7px 14px; border: none; border-radius: 8px; background: var(--primary); color: #fff; cursor: pointer; }
.btn.ghost { background: transparent; border: 1px solid var(--border); color: var(--text); }
.btn:disabled { opacity: .6; cursor: default; }
.msg { font-size: 13px; color: var(--primary); }
</style>
