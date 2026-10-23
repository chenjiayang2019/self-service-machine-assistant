<script setup lang="ts">
definePageMeta({ keepalive: true, help: '单台终端的详细信息：在线状态、硬件模块、历史上报（最新在前）。分组名用于「按分组」批量发布，与发布页填写的分组名需一致。' })
import { deviceLabel, fmtAgo, fmtTime, statusText } from '~/composables/useFormat'
import { errText } from '~/composables/useApi'

const route = useRoute()
const { $api } = useNuxtApp()
const deviceId = computed(() => String(route.params.id))

const { data, refresh } = await useFetch<any>(() => `/api/admin/devices/${deviceId.value}`, {
  default: () => null,
  $fetch: $api
})

useHead({ title: '设备详情 - 自助机后台管理系统' })

/**
 * 系统资源一行文案。终端上报里这些字段可能整块缺失（老版本终端、或只报了部分模块），
 * 缺哪个就显示「-」；运行时长尤其不能兜底成 0，否则「从没上报过」会被读成「刚重启过」。
 */
const sysSummary = computed(() => {
  const s = data.value?.data?.latest?.system
  if (!s) return '-'
  const pct = (v: unknown) => (typeof v === 'number' && Number.isFinite(v) ? `${v}%` : '-')
  const disk = typeof s.diskFreeGB === 'number' && Number.isFinite(s.diskFreeGB) ? `${s.diskFreeGB}GB` : '-'
  const up = typeof s.uptimeSec === 'number' && s.uptimeSec > 0 ? `${Math.round(s.uptimeSec / 3600)}h` : '-'
  return `CPU ${pct(s.cpuUsage)} · 内存 ${pct(s.memUsage)} · 磁盘剩余 ${disk} · 运行 ${up}`
})

// ---------- 远程截屏：最近几张诊断快照（台账页「截屏」按钮下发指令，终端截屏上传） ----------
const screenshots = ref<Array<{ name: string, taskId: string, createdAt: string, url: string }>>([])
const shotsLoading = ref(false)
const preview = ref('')
var shotsVersion = 0

async function loadScreenshots() {
  if (!deviceId.value) return
  var v = ++shotsVersion
  shotsLoading.value = true
  try
  {
    var r: any = await $api(`/api/admin/system/screenshots/${encodeURIComponent(deviceId.value)}`)
    if (v !== shotsVersion) return
    screenshots.value = r?.data?.items ?? []
  }
  catch (e: any)
  {
    if (v === shotsVersion) screenshots.value = []
  }
  finally
  {
    if (v === shotsVersion) shotsLoading.value = false
  }
}

onMounted(loadScreenshots)

const { notify } = useToast()

/** 模块状态 → el-tag 类型（与概览页同一套口径：online/warning/error） */
const moduleTagType = (s?: string) =>
  s === 'online' ? 'success' : s === 'warning' ? 'warning' : s === 'error' ? 'danger' : 'info'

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
const historyPage = ref(1)
const historyLoading = ref(false)

async function loadHistory(page = 1) {
  historyPage.value = page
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
    <el-page-header class="mb" @back="navigateTo('/devices')">
      <template #content><span class="title">设备详情</span></template>
      <template #extra>
        <el-button size="small" @click="refresh(); loadHistory(historyPage)">刷新</el-button>
      </template>
    </el-page-header>

    <el-card v-if="data?.data" shadow="never" class="mb">
      <template #header>
        <div class="card-head"><span>基本信息</span></div>
      </template>

      <el-descriptions :column="2" border size="small">
        <el-descriptions-item label="名称">
          {{ deviceLabel({ deviceId: data.data.deviceId, deviceName: data.data.latest?.deviceName }) }}
        </el-descriptions-item>
        <el-descriptions-item label="设备 ID"><span class="mono">{{ data.data.deviceId }}</span></el-descriptions-item>
        <el-descriptions-item label="在线状态">
          <el-tag size="small" effect="plain" :type="data.data.online ? 'success' : 'info'">
            {{ data.data.online ? '在线' : '离线' }}
          </el-tag>
        </el-descriptions-item>
        <el-descriptions-item label="当前版本"><span class="mono">v{{ data.data.appVersion || '-' }}</span></el-descriptions-item>
        <el-descriptions-item label="首次接入"><span class="muted">{{ fmtTime(data.data.firstSeen) }}</span></el-descriptions-item>
        <el-descriptions-item label="最近上报">
          <span class="muted">{{ fmtTime(data.data.lastSeen) }}（{{ fmtAgo(data.data.lastSeen) }}）</span>
        </el-descriptions-item>
        <el-descriptions-item label="上报条数">{{ data.data.reportCount }}</el-descriptions-item>
        <el-descriptions-item v-if="data.data.latest?.system" label="系统资源">
          <span class="muted">{{ sysSummary }}</span>
        </el-descriptions-item>
        <el-descriptions-item v-if="data.data.latest?.modules?.length" label="模块状态" :span="2">
          <el-tag
            v-for="m in data.data.latest.modules"
            :key="m.name"
            size="small"
            effect="plain"
            :type="moduleTagType(m.status)"
            style="margin: 2px 6px 2px 0"
          >{{ m.name }}·{{ statusText(m.status) }}</el-tag>
        </el-descriptions-item>
      </el-descriptions>

      <div class="group-edit">
        <span class="group-label">所属分组</span>
        <el-input
          v-model="groupDraft"
          placeholder="如：华北区 / A 组（留空表示不分组）"
          clearable
          style="max-width: 320px;"
        />
        <el-button type="primary" :loading="saving" @click="saveGroup">保存分组</el-button>
      </div>
      <p class="hint">分组用于「升级发布」按组批量推送：在发布页选择「分组」范围并填入此处相同的分组名即可。</p>
    </el-card>

    <el-card v-if="data?.data" shadow="never">
      <template #header>
        <div class="card-head">
          <span>历史上报日志</span>
          <span class="muted">最新在前 · 共 {{ history.total }} 条</span>
        </div>
      </template>

      <el-table
        :data="history.items"
        size="small"
        stripe
        v-loading="historyLoading"
        empty-text="暂无历史上报"
        max-height="520"
      >
        <el-table-column label="时间" width="180">
          <template #default="{ row }"><span class="muted">{{ fmtTime(row.timestamp) }}</span></template>
        </el-table-column>
        <el-table-column prop="seq" label="Seq" width="90" />
        <el-table-column label="版本" width="110">
          <template #default="{ row }"><span class="mono">{{ row.appVersion ? 'v' + row.appVersion : '-' }}</span></template>
        </el-table-column>
        <el-table-column label="模块状态" min-width="320">
          <template #default="{ row }">
            <el-tag
              v-for="m in row.modules ?? []"
              :key="m.name"
              size="small"
              effect="plain"
              :type="moduleTagType(m.status)"
              style="margin: 2px 6px 2px 0"
            >{{ m.name }}·{{ statusText(m.status) }}</el-tag>
            <span v-if="!(row.modules ?? []).length" class="muted">暂无</span>
          </template>
        </el-table-column>
      </el-table>

      <div class="pager">
        <el-pagination
          v-model:current-page="historyPage"
          :page-size="PAGE_SIZE"
          :total="history.total"
          layout="total, prev, pager, next"
          background
          hide-on-single-page
          @current-change="loadHistory"
        />
      </div>
    </el-card>

    <el-card shadow="never" class="mb">
      <template #header>
        <div class="card-head">
          <span class="title">最近截图</span>
          <span class="muted">台账页「截屏」按钮下发指令，终端截屏回传，最多保留 5 张</span>
          <span style="flex: 1"></span>
          <el-button size="small" :loading="shotsLoading" @click="loadScreenshots">刷新</el-button>
        </div>
      </template>
      <el-empty v-if="!shotsLoading && !screenshots.length" description="暂无截图" :image-size="70" />
      <div v-else class="shots">
        <div v-for="s in screenshots" :key="s.name" class="shot">
          <img :src="s.url" :alt="s.createdAt" loading="lazy" @click="preview = s.url" />
          <div class="shot-meta mono">{{ s.createdAt }} · 任务 {{ s.taskId }}</div>
        </div>
      </div>
    </el-card>

    <el-image-viewer v-if="preview" :url-list="[preview]" @close="preview = ''" />

    <el-card v-if="data && data.code === 404" shadow="never">
      <el-empty description="设备不存在" :image-size="90" />
    </el-card>
    <el-card v-else-if="!data" shadow="never">
      <el-empty description="加载中…" :image-size="90" />
    </el-card>
  </div>
</template>

<style scoped>
.mb { margin-bottom: 16px; }
.title { font-size: 16px; font-weight: 600; }
.card-head { display: flex; align-items: center; gap: 10px; }
.card-head .muted { font-size: 12.5px; color: var(--muted, #94a3b8); }
.group-edit {
  display: flex; align-items: center; gap: 10px; flex-wrap: wrap;
  border-top: 1px solid var(--border, #e5e7eb); padding-top: 16px; margin-top: 16px;
}
.group-label { width: 70px; color: var(--muted, #94a3b8); font-size: 13px; }
.hint { margin-top: 10px; font-size: 12px; color: var(--muted, #94a3b8); }
.pager { display: flex; justify-content: flex-end; margin-top: 12px; }
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
.shots { display: flex; flex-wrap: wrap; gap: 12px; }
.shot { width: 340px; cursor: zoom-in; }
.shot img { width: 100%; border: 1px solid var(--border, #e5e7eb); border-radius: 4px; display: block; }
.shot-meta { margin-top: 4px; font-size: 11px; color: var(--muted, #94a3b8); }
</style>
