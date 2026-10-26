<script setup lang="ts">
import { errText } from '~/composables/useApi'
definePageMeta({ keepalive: true , help: '从「在线自助机」采集运行日志：先按类型获取文件清单，再按需预览或下载。「超过 10 KB 的文件禁止在线预览，只能下载」；采用「任务下发 + 终端上传」，终端位于内网/NAT 后也可用。'})
useHead({ title: '运行日志 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { notify } = useToast()

/** 超过该大小禁止在线预览（只能下载）：避免大文件把浏览器/接口拖垮 */
const PREVIEW_MAX_BYTES = 10 * 1024

const { data: devicesData } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: $api })
const devices = computed<any[]>(() => devicesData.value?.data?.devices ?? [])

const deviceId = ref('')
const invBusy = ref(false)
const invFiles = ref<any[]>([])
const fileBusy = ref('')
const activeType = ref('')
const preview = reactive({ open: false, title: '', content: '', truncated: false })

/** 按「类型」分组（每个类型一个 tab） */
const grouped = computed(() => {
  const map = new Map<string, { label: string, files: any[] }>()
  for (const f of invFiles.value) {
    const key = f.type ?? ''
    if (!map.has(key)) map.set(key, { label: f.label || key, files: [] })
    map.get(key)!.files.push(f)
  }
  return [...map.entries()].map(([type, v]) => ({ type, label: v.label, files: v.files }))
})

/** 当前 tab 的文件（类型被清空/失效时回退到第一个 tab） */
const activeFiles = computed<any[]>(() => {
  const g = grouped.value.find(x => x.type === activeType.value) ?? grouped.value[0]
  return g?.files ?? []
})

const canPreview = (f: any) => (f?.size ?? 0) <= PREVIEW_MAX_BYTES

/** 设备没填别名时下拉文案就是一长串 deviceId，选中后 320px 必然截断，用原生 title 兜住全文 */
const deviceLabel = (d: any) => `${d.deviceName || d.deviceId}${d.online === false ? '（离线）' : ''}`
const selectedLabel = computed(() => {
  const d = devices.value.find((x: any) => x.deviceId === deviceId.value)
  return d ? deviceLabel(d) : ''
})

function fmtSize(n: number) {
  if (!n && n !== 0) return '-'
  if (n < 1024) return `${n} B`
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`
  return `${(n / 1024 / 1024).toFixed(2)} MB`
}

/** 轮询任务直到终态（终端轮询周期 20s，留足 90s） */
async function waitTask(id: string, timeoutMs = 90000): Promise<any> {
  const deadline = Date.now() + timeoutMs
  while (Date.now() < deadline) {
    const res = await $api<any>('/api/admin/logs/task', { query: { id } })
    if (res.code === 0) {
      const t = res.data
      if (t.status === 'done' || t.status === 'failed') return t
    }
    await new Promise(r => setTimeout(r, 2000))
  }
  return null
}

async function fetchInventory() {
  if (!deviceId.value) {
    notify('请先选择设备', false)
    return
  }
  invBusy.value = true
  invFiles.value = []
  activeType.value = ''
  try {
    const res = await $api<any>('/api/admin/logs/request', {
      method: 'POST',
      body: { deviceId: deviceId.value, kind: 'inventory' }
    })
    if (res.code !== 0) {
      notify(res.message || '下发失败', false)
      return
    }
    notify('已下发「获取日志清单」任务，等待终端响应（最多约 20 秒）…')
    const t = await waitTask(res.data.id)
    if (!t) {
      notify('等待终端响应超时（终端可能离线，或未在「连接配置」填写服务器地址）', false)
      return
    }
    if (t.status !== 'done') {
      notify(t.message || '清单任务失败', false)
      return
    }
    const payload = JSON.parse(t.payload || '{}')
    invFiles.value = payload.files ?? []
    activeType.value = grouped.value[0]?.type ?? ''
    notify(`已获取 ${invFiles.value.length} 个日志文件`)
  } catch (err: any) {
    notify(errText(err, '获取清单失败'), false)
  } finally {
    invBusy.value = false
  }
}

async function fetchFile(f: any, download: boolean) {
  if (!deviceId.value) return
  // 大文件禁止在线预览（双保险：按钮已禁用，这里再拦一次）
  if (!download && !canPreview(f)) {
    notify('该文件超过 10 KB，仅支持下载', false)
    return
  }
  fileBusy.value = f.name
  try {
    const res = await $api<any>('/api/admin/logs/request', {
      method: 'POST',
      body: { deviceId: deviceId.value, kind: 'file', type: f.type, file: f.name }
    })
    if (res.code !== 0) {
      notify(res.message || '下发失败', false)
      return
    }
    notify(`已下发「取文件」任务：${f.name}，等待终端响应…`)
    const t = await waitTask(res.data.id)
    if (!t) {
      notify('等待终端响应超时', false)
      return
    }
    if (t.status !== 'done') {
      notify(t.message || '取文件失败', false)
      return
    }
    const payload = JSON.parse(t.payload || '{}')
    const content = String(payload.content ?? '')

    if (download) {
      const blob = new Blob([content], { type: 'text/plain;charset=utf-8' })
      const url = URL.createObjectURL(blob)
      const a = document.createElement('a')
      a.href = url
      a.download = f.name
      a.click()
      URL.revokeObjectURL(url)
      notify(`已下载 ${f.name}`)
    } else {
      preview.open = true
      preview.title = `${f.label || f.type} · ${f.name}`
      preview.content = content
      preview.truncated = !!payload.truncated
    }
  } catch (err: any) {
    notify(errText(err, '取文件失败'), false)
  } finally {
    fileBusy.value = ''
  }
}
</script>

<template>
  <div>
    <el-card shadow="never">
      <template #header>
        <div class="card-head">
          <span>日志采集</span>
          <span class="muted">终端每 20 秒轮询一次任务，下发后请稍候</span>
        </div>
      </template>

      <div class="toolbar">
        <el-select
          v-model="deviceId"
          filterable
          placeholder="选择目标设备"
          style="width: 320px;"
          :title="selectedLabel"
          @change="invFiles = []; activeType = ''"
        >
          <el-option
            v-for="d in devices"
            :key="d.deviceId"
            :value="d.deviceId"
            :label="deviceLabel(d)"
          />
        </el-select>
        <el-button type="primary" :loading="invBusy" :disabled="!deviceId" @click="fetchInventory">
          {{ invBusy ? '采集中…' : '获取日志清单' }}
        </el-button>
      </div>

      <template v-if="grouped.length">
        <el-tabs v-model="activeType" style="margin-top: 6px;">
          <el-tab-pane
            v-for="g in grouped"
            :key="g.type"
            :name="g.type"
            :label="`${g.label}（${g.files.length}）`"
          >
            <el-table :data="activeFiles" size="small" stripe>
              <el-table-column label="文件" min-width="260">
                <template #default="{ row }"><span class="mono">{{ row.name }}</span></template>
              </el-table-column>
              <el-table-column label="大小" width="120">
                <template #default="{ row }"><span class="muted">{{ fmtSize(row.size) }}</span></template>
              </el-table-column>
              <el-table-column label="修改时间" width="190">
                <template #default="{ row }"><span class="muted">{{ row.modified }}</span></template>
              </el-table-column>
              <el-table-column label="操作" width="230">
                <template #default="{ row }">
                  <el-button
                    size="small"
                    :disabled="fileBusy === row.name || !canPreview(row)"
                    :title="canPreview(row) ? '' : '超过 10 KB，禁止在线预览'"
                    @click="fetchFile(row, false)"
                  >在线预览</el-button>
                  <el-button size="small" :loading="fileBusy === row.name" @click="fetchFile(row, true)">下载</el-button>
                  <span v-if="!canPreview(row)" class="muted" style="margin-left: 6px; font-size: 12px;">仅可下载</span>
                </template>
              </el-table-column>
            </el-table>
          </el-tab-pane>
        </el-tabs>
      </template>
      <el-empty
        v-else
        :description="invBusy ? '正在等待终端上报清单…' : '尚未获取清单（选择设备后点「获取日志清单」）'"
        :image-size="80"
      />
    </el-card>

    <el-dialog v-model="preview.open" :title="preview.title" width="1000px" destroy-on-close>
      <el-alert
        v-if="preview.truncated"
        type="warning"
        :closable="false"
        show-icon
        title="文件较大，终端已截断，仅显示尾部内容。"
        style="margin-bottom: 8px;"
      />
      <pre class="log-pre">{{ preview.content || '(空)' }}</pre>
    </el-dialog>
  </div>
</template>

<style scoped>
.log-pre {
  max-height: 60vh;
  overflow: auto;
  background: #0f172a;
  color: #e2e8f0;
  padding: 14px;
  border-radius: 8px;
  font-size: 12px;
  line-height: 1.5;
  white-space: pre-wrap;
  word-break: break-all;
}
.card-head { display: flex; align-items: center; gap: 10px; }
.card-head .muted { font-size: 12.5px; color: var(--muted, #94a3b8); }
.toolbar { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
</style>
