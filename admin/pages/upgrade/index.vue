<script setup lang="ts">
useHead({ title: '升级管理 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { data: tasksData, refresh: refreshTasks } = await useFetch<any>('/api/admin/upgrade/tasks', { default: () => null, $fetch: $api })
const { data: groupsData } = await useFetch<any>('/api/admin/devices/groups', { default: () => null, $fetch: $api })
const existingGroups = computed(() => groupsData.value?.data ?? [])

const form = reactive({
  version: '',
  packageUrl: '',
  sha256: '',
  size: 0,
  scopeType: 'all',
  deviceIds: '',
  groups: '',
  minCurrentVersion: '',
  windowStart: '',
  windowEnd: '',
  forceUpgrade: false,
  releaseNote: ''
})

const uploading = ref(false)
const publishing = ref(false)
const message = ref('')
const messageOk = ref(false)

async function onUploadFile(e: Event) {
  const input = e.target as HTMLInputElement
  const file = input.files?.[0]
  if (!file) return
  uploading.value = true
  message.value = ''
  try {
    const fd = new FormData()
    fd.append('file', file)
    const res = await $api<any>('/api/admin/upgrade/upload', { method: 'POST', body: fd })
    if (res.code === 0) {
      form.packageUrl = res.data.packageUrl
      form.sha256 = res.data.sha256
      form.size = res.data.size
      message.value = `升级包已上传：${res.data.originalName}`
      messageOk.value = true
    } else {
      message.value = res.message || '上传失败'
      messageOk.value = false
    }
  } catch (err: any) {
    // createError 走 HTTP 错误码时 $fetch 抛错，message 在 data 中
    message.value = err?.data?.message ?? err?.message ?? '上传失败'
    messageOk.value = false
  } finally {
    uploading.value = false
    input.value = ''
  }
}

async function publish() {
  publishing.value = true
  message.value = ''
  try {
    const res = await $api<any>('/api/admin/upgrade/publish', {
      method: 'POST',
      body: {
        version: form.version,
        packageUrl: form.packageUrl,
        sha256: form.sha256,
        size: form.size,
        scopeType: form.scopeType,
        deviceIds: form.scopeType === 'deviceIds'
          ? form.deviceIds.split(/[\s,;，；]+/).filter(Boolean) : undefined,
        groups: form.scopeType === 'groups'
          ? form.groups.split(/[\s,;，；]+/).filter(Boolean) : undefined,
        minCurrentVersion: form.minCurrentVersion || undefined,
        windowStart: form.windowStart ? new Date(form.windowStart).toISOString() : undefined,
        windowEnd: form.windowEnd ? new Date(form.windowEnd).toISOString() : undefined,
        forceUpgrade: form.forceUpgrade,
        releaseNote: form.releaseNote || undefined
      }
    })
    if (res.code === 0) {
      message.value = `任务 ${res.data.id} 发布成功`
      messageOk.value = true
      form.version = ''; form.packageUrl = ''; form.sha256 = ''; form.size = 0
      form.minCurrentVersion = ''; form.windowStart = ''; form.windowEnd = ''
      form.forceUpgrade = false; form.releaseNote = ''
      await refreshTasks()
    } else {
      message.value = res.message || '发布失败'
      messageOk.value = false
    }
  } catch (err: any) {
    // createError 走 HTTP 错误码时 $fetch 抛错，message 在 data 中
    message.value = err?.data?.message ?? err?.message ?? '发布失败'
    messageOk.value = false
  } finally {
    publishing.value = false
  }
}

const fmtTime = (iso?: string) => (iso ? new Date(iso).toLocaleString() : '不限')
const pkgName = (url?: string) => (url ? url.split('/').pop() : '-')
</script>

<template>
  <div>
    <h1 class="page-title">升级管理</h1>
    <p class="page-sub">发布升级包（版本号 / 升级范围 / 升级时间），并跟踪各终端执行结果。</p>

    <div class="card">
      <h2>发布升级任务</h2>
      <div class="form-grid">
        <div class="form-item">
          <label>目标版本号（如 2.1.0）</label>
          <input v-model="form.version" placeholder="2.1.0" />
        </div>
        <div class="form-item">
          <label>升级包（上传后自动填写地址与校验值）</label>
          <input type="file" @change="onUploadFile" :disabled="uploading" />
        </div>
        <div class="form-item full">
          <label>包地址（上传自动填入，也可填写外部 URL，需支持 HTTP Range）</label>
          <input v-model="form.packageUrl" placeholder="/packages/xxx.zip 或 https://..." />
        </div>
        <div class="form-item">
          <label>SHA-256</label>
          <input v-model="form.sha256" placeholder="上传后自动填入" class="mono" />
        </div>
        <div class="form-item">
          <label>升级范围</label>
          <select v-model="form.scopeType">
            <option value="all">全部终端</option>
            <option value="deviceIds">指定终端</option>
            <option value="groups">分组</option>
          </select>
        </div>
        <div v-if="form.scopeType === 'deviceIds'" class="form-item full">
          <label>设备 ID 列表（逗号或换行分隔）</label>
          <textarea v-model="form.deviceIds" placeholder="SM-0001, SM-0002" />
        </div>
        <div v-if="form.scopeType === 'groups'" class="form-item full">
          <label>分组名（逗号或换行分隔；可输入已有分组或新建）</label>
          <input v-model="form.groups" list="existing-groups" placeholder="华北区, A组" />
          <datalist id="existing-groups">
            <option v-for="g in existingGroups" :key="g" :value="g" />
          </datalist>
        </div>
        <div class="form-item">
          <label>最低可升级版本（低于此版本的终端不下发，选填）</label>
          <input v-model="form.minCurrentVersion" placeholder="2.0.0" />
        </div>
        <div class="form-item">
          <label>升级时间窗 - 开始（选填，应用切换仅在此窗口执行）</label>
          <input v-model="form.windowStart" type="datetime-local" />
        </div>
        <div class="form-item">
          <label>升级时间窗 - 结束</label>
          <input v-model="form.windowEnd" type="datetime-local" />
        </div>
        <div class="form-item full">
          <label class="checkline">
            <input v-model="form.forceUpgrade" type="checkbox" />
            紧急强更（忽略时间窗立即应用，慎用）
          </label>
        </div>
        <div class="form-item full">
          <label>发布说明（选填）</label>
          <textarea v-model="form.releaseNote" />
        </div>
      </div>
      <div class="actions mt">
        <button class="btn" :disabled="publishing || uploading || !form.version || !form.packageUrl" @click="publish">
          {{ publishing ? '发布中...' : '发布升级任务' }}
        </button>
        <span v-if="message" :style="{ color: messageOk ? 'var(--ok)' : 'var(--err)' }">{{ message }}</span>
      </div>
    </div>

    <div class="card">
      <h2>任务看板</h2>
      <table v-if="(tasksData?.data?.tasks ?? []).length" class="table">
        <thead>
          <tr>
            <th>任务</th><th>版本</th><th>范围</th><th>时间窗</th><th>强更</th>
            <th>触达</th><th>成功</th><th>失败</th><th>状态</th><th>发布时间</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="t in tasksData.data.tasks" :key="t.id">
            <td>
              <div class="mono">{{ t.id }}</div>
              <div class="muted mono" style="max-width: 220px; overflow: hidden; text-overflow: ellipsis">{{ pkgName(t.packageUrl) }}</div>
            </td>
            <td class="mono">v{{ t.version }}</td>
            <td class="muted">
              {{ t.scope.type === 'all' ? '全部终端' : t.scope.type === 'deviceIds' ? `指定 ${t.scope.deviceIds?.length ?? 0} 台` : `分组(${t.scope.groups?.join('/') ?? ''})` }}
            </td>
            <td class="muted">{{ fmtTime(t.window?.start) }} ~ {{ fmtTime(t.window?.end) }}</td>
            <td><span v-if="t.forceUpgrade" class="badge err">强更</span><span v-else class="muted">-</span></td>
            <td>{{ t.stats.reachedDevices }}</td>
            <td style="color: var(--ok)">{{ t.stats.successDevices }}</td>
            <td style="color: var(--err)">{{ t.stats.failedDevices }}</td>
            <td><span class="badge" :class="t.status === 'active' ? 'info' : 'off'">{{ t.status === 'active' ? '进行中' : '已取消' }}</span></td>
            <td class="muted">{{ new Date(t.createdAt).toLocaleString() }}</td>
          </tr>
        </tbody>
      </table>
      <div v-else class="empty">暂无升级任务</div>
    </div>
  </div>
</template>
