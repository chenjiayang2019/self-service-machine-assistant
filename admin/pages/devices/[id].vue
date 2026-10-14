<script setup lang="ts">
import { deviceLabel, fmtAgo, fmtTime, statusText } from '~/composables/useFormat'

const route = useRoute()
const { $api } = useNuxtApp()
const deviceId = computed(() => String(route.params.id))

const { data, refresh } = await useFetch<any>(() => `/api/admin/devices/${deviceId.value}`, {
  default: () => null,
  $fetch: $api
})

useHead({ title: '设备详情 - 自助机后台管理系统' })

const { toast, notify } = useToast()
const errText = (err: any, fallback: string) => err?.data?.message ?? err?.message ?? fallback

// ---------- 分组编辑 ----------
const groupDraft = ref('')
watch(
  () => data.value?.data?.group,
  g => { groupDraft.value = g ?? '' },
  { immediate: true }
)

const saving = ref(false)
async function saveGroup() {
  saving.value = true
  try {
    const r: any = await $api(`/api/admin/devices/${deviceId.value}`, {
      method: 'PATCH',
      body: { group: groupDraft.value }
    })
    if (r.code !== 0) throw new Error(r.message || '保存失败')
    notify('分组已保存')
    await refresh()
  } catch (e: any) {
    notify(errText(e, '保存失败'), false)
  } finally {
    saving.value = false
  }
}

// ---------- 历史日志（分页） ----------
const PAGE_SIZE = 20
const history = ref<any>({ items: [], total: 0, page: 1, pageSize: PAGE_SIZE, totalPages: 1 })
const historyLoading = ref(false)

async function loadHistory(page = 1) {
  historyLoading.value = true
  try {
    const r: any = await $api(
      `/api/admin/devices/${deviceId.value}/reports?page=${page}&pageSize=${PAGE_SIZE}`
    )
    if (r.code !== 0) throw new Error(r.message || '加载失败')
    history.value = r.data
  } catch (e: any) {
    notify(errText(e, '历史日志加载失败'), false)
  } finally {
    historyLoading.value = false
  }
}

onMounted(() => loadHistory(1))
</script>

<template>
  <div>
    <h1 class="page-title">设备详情</h1>
    <p class="page-sub">
      <span class="mono">{{ deviceId }}</span>
      <NuxtLink to="/devices" style="margin-left: 12px; color: var(--primary)">← 返回台账</NuxtLink>
    </p>

    <div v-if="data?.data" class="card">
      <h2>基本信息</h2>
      <table class="table">
        <tbody>
          <tr><td class="kv-k">名称</td><td>{{ deviceLabel({ deviceId: data.data.deviceId, deviceName: data.data.latest?.deviceName }) }}</td></tr>
          <tr><td class="kv-k">设备 ID</td><td class="mono">{{ data.data.deviceId }}</td></tr>
          <tr><td class="kv-k">在线状态</td><td><StatusBadge :status="data.data.online ? 'online' : 'offline'" :label="data.data.online ? '在线' : '离线'" /></td></tr>
          <tr><td class="kv-k">当前版本</td><td class="mono">v{{ data.data.appVersion || '-' }}</td></tr>
          <tr><td class="kv-k">首次接入</td><td>{{ fmtTime(data.data.firstSeen) }}</td></tr>
          <tr><td class="kv-k">最近上报</td><td>{{ fmtTime(data.data.lastSeen) }}（{{ fmtAgo(data.data.lastSeen) }}）</td></tr>
          <tr><td class="kv-k">上报条数</td><td>{{ data.data.reportCount }}</td></tr>
          <tr v-if="data.data.latest?.system">
            <td class="kv-k">系统资源</td>
            <td class="muted">
              CPU {{ data.data.latest.system.cpuUsage ?? '-' }}% ·
              内存 {{ data.data.latest.system.memUsage ?? '-' }}% ·
              磁盘剩余 {{ data.data.latest.system.diskFreeGB ?? '-' }}GB ·
              运行 {{ Math.round((data.data.latest.system.uptimeSec ?? 0) / 3600) }}h
            </td>
          </tr>
          <tr v-if="data.data.latest?.modules?.length">
            <td class="kv-k">模块状态</td>
            <td>
              <span v-for="m in data.data.latest.modules" :key="m.name" style="margin-right: 6px">
                <StatusBadge :status="m.status" :label="`${m.name}·${statusText(m.status)}`" />
              </span>
            </td>
          </tr>
        </tbody>
      </table>

      <div class="group-edit">
        <label class="kv-k">所属分组</label>
        <input v-model="groupDraft" class="input" placeholder="如：华北区 / A 组（留空表示不分组）" />
        <button class="btn" :disabled="saving" @click="saveGroup">{{ saving ? '保存中…' : '保存分组' }}</button>
      </div>
      <p class="hint">分组用于「升级发布」按组批量推送：在发布页选择「分组」范围并填入此处相同的分组名即可。</p>
    </div>

    <div v-if="data?.data" class="card">
      <h2>历史上报日志（最新在前）</h2>
      <div v-if="history.items.length" class="table-wrap">
        <table class="table">
          <thead>
            <tr><th>时间</th><th>Seq</th><th>版本</th><th>模块状态</th></tr>
          </thead>
          <tbody>
            <tr v-for="(h, i) in history.items" :key="i">
              <td class="muted">{{ fmtTime(h.timestamp) }}</td>
              <td>{{ h.seq }}</td>
              <td class="mono">{{ h.appVersion ? 'v' + h.appVersion : '-' }}</td>
              <td>
                <span v-for="m in h.modules" :key="m.name" style="margin-right: 6px">
                  <StatusBadge :status="m.status" :label="`${m.name}·${statusText(m.status)}`" />
                </span>
                <span v-if="!h.modules?.length" class="muted">暂无</span>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="empty">{{ historyLoading ? '加载中…' : '暂无历史上报' }}</div>

      <AppPagination
        v-if="history.total > PAGE_SIZE"
        :page="history.page"
        :total-pages="history.totalPages"
        :total="history.total"
        @change="loadHistory"
      />
    </div>

    <div v-if="data && data.code === 404" class="card empty">设备不存在</div>
    <div v-else-if="!data" class="card empty">加载中…</div>

    <AppToast :text="toast.text" :ok="toast.ok" />
  </div>
</template>

<style scoped>
.kv-k { width: 140px; color: var(--text-2); }
.group-edit {
  display: flex; align-items: center; gap: 10px; flex-wrap: wrap;
  border-top: 1px solid var(--border); padding-top: 16px; margin-top: 6px;
}
.group-edit .input {
  flex: 1; min-width: 220px; padding: 8px 10px; border: 1px solid var(--border);
  border-radius: 8px; background: #fff; color: var(--text); font-size: 13px;
}
.hint { margin-top: 10px; font-size: 12px; color: var(--text-2); }
</style>
