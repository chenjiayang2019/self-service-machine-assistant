<script setup lang="ts">
const route = useRoute()
const { $api } = useNuxtApp()
const deviceId = computed(() => String(route.params.deviceId))

const { data, refresh } = await useFetch<any>(`/api/admin/devices/${deviceId.value}`, {
  default: () => null,
  $fetch: $api
})

const groupDraft = ref('')
watch(
  () => data.value?.data?.group,
  g => { groupDraft.value = g ?? '' },
  { immediate: true }
)

const saving = ref(false)
const msg = ref('')

async function saveGroup() {
  saving.value = true
  msg.value = ''
  try {
    await $api(`/api/admin/devices/${deviceId.value}`, {
      method: 'PATCH',
      body: { group: groupDraft.value }
    })
    msg.value = '已保存'
    refresh()
  } catch (e: any) {
    msg.value = e?.data?.message || '保存失败'
  } finally {
    saving.value = false
  }
}

useHead({ title: '设备详情 - 自助机后台管理系统' })
</script>

<template>
  <div>
    <h1 class="page-title">设备详情</h1>
    <p class="page-sub">
      <span class="mono">{{ deviceId }}</span>
      <NuxtLink to="/devices" style="margin-left:12px;color:var(--primary)">← 返回台账</NuxtLink>
    </p>

    <div v-if="data?.data" class="card">
      <div class="kv">
        <div><span class="k">设备 ID</span><span class="v mono">{{ data.data.deviceId }}</span></div>
        <div><span class="k">在线</span><span class="v"><span class="badge" :class="data.data.online ? 'ok' : 'off'">{{ data.data.online ? '在线' : '离线' }}</span></span></div>
        <div><span class="k">版本</span><span class="v mono">v{{ data.data.appVersion || '-' }}</span></div>
        <div><span class="k">首次接入</span><span class="v muted">{{ new Date(data.data.firstSeen).toLocaleString() }}</span></div>
        <div><span class="k">最近上报</span><span class="v muted">{{ new Date(data.data.lastSeen).toLocaleString() }}</span></div>
        <div><span class="k">上报条数</span><span class="v">{{ data.data.reportCount }}</span></div>
      </div>

      <div class="group-edit">
        <label class="k">所属分组</label>
        <input v-model="groupDraft" class="input" placeholder="如：华北区 / A 组（留空表示不分组）" />
        <button class="btn" :disabled="saving" @click="saveGroup">{{ saving ? '保存中…' : '保存分组' }}</button>
        <span v-if="msg" class="msg">{{ msg }}</span>
      </div>
      <p class="hint">分组用于「升级发布」按组批量推送：在发布页选择「分组」范围并填入此处相同的分组名即可。</p>
    </div>

    <div v-else class="card empty">加载中或设备不存在</div>
  </div>
</template>

<style scoped>
.kv { display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: 14px 24px; margin-bottom: 20px; }
.kv .k { display: block; font-size: 12px; color: var(--muted); margin-bottom: 4px; }
.kv .v { font-size: 14px; }
.group-edit { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; border-top: 1px solid var(--border); padding-top: 16px; }
.group-edit .k { font-size: 13px; color: var(--text); }
.input { flex: 1; min-width: 220px; padding: 8px 10px; border: 1px solid var(--border); border-radius: 8px; background: var(--bg); color: var(--text); }
.btn { padding: 8px 16px; border: none; border-radius: 8px; background: var(--primary); color: #fff; cursor: pointer; }
.btn:disabled { opacity: .6; cursor: default; }
.msg { font-size: 13px; color: var(--primary); }
.hint { margin-top: 10px; font-size: 12px; color: var(--muted); }
</style>
