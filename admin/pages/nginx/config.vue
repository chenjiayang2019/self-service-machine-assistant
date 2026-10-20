<template>
  <div>
    <div class="page-head">
      <h1>前端配置编辑</h1>
      <span class="muted">编辑 nginx 配置并下发；服务端校验失败会保留终端现有配置</span>
      <span style="flex: 1"></span>
      <el-button @click="navigateTo('/nginx')">返回列表</el-button>
    </div>

    <el-card shadow="never" class="cfg-card">
      <div class="cfg-toolbar">
        <el-select v-model="deviceId" filterable placeholder="选择设备（不选=以最近发布的配置为底稿）" style="width: 360px;" @change="loadConfig">
          <el-option v-for="d in devices" :key="d.deviceId" :value="d.deviceId" :label="`${d.deviceName || d.deviceId}（${d.deviceId}）`" />
        </el-select>
        <el-tag v-if="source" size="small" effect="plain" style="margin-left: 10px;">来源：{{ source === 'published' ? '最近发布' : '设备上报' }}</el-tag>
        <span style="flex: 1"></span>
        <el-button :loading="loading" :disabled="!deviceId" @click="loadConfig">重新加载</el-button>
        <el-button type="primary" :loading="applying" :disabled="!deviceId || !configText" @click="applyConfig">校验并下发</el-button>
      </div>

      <el-input
        v-model="configText"
        type="textarea"
        :rows="24"
        class="cfg-editor"
        placeholder="# nginx 配置（server/location/proxy_pass/try_files 等）"
        spellcheck="false"
      />
      <div class="muted" style="font-size: 12px; margin-top: 6px;">
        提示：proxy_pass 结尾带 / 会替换匹配前缀，不带则原样转发；不支持 WebSocket 升级；proxy_set_header 的值按字面量处理。
      </div>
    </el-card>
  </div>
</template>

<script setup lang="ts">
useHead({ title: '前端配置编辑' })

const { notify } = useToast()
const api = (useNuxtApp() as any).$api as any

definePageMeta({ help: '编辑指定终端的 nginx 配置并下发。服务端会先校验，失败时终端保留现有配置不受影响。' })

const { data: devicesData } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: api })
const devices = computed<any[]>(() => devicesData.value?.data?.devices ?? [])

const deviceId = ref('')
const configText = ref('')
const source = ref('')
const loading = ref(false)
const applying = ref(false)

function errMsg(e: any) {
  return e?.data?.message ?? e?.data?.data?.message ?? e?.message ?? '操作失败'
}

async function loadConfig() {
  if (!deviceId.value) return
  loading.value = true
  try {
    const r: any = await api(`/api/admin/nginx/config?deviceId=${encodeURIComponent(deviceId.value)}`)
    if (r.code !== 0) throw new Error(r.message || '加载失败')
    configText.value = r?.data?.configText ?? ''
    source.value = r?.data?.source ?? ''
    if (!configText.value) notify('该设备暂无配置，可从空白开始编写', false)
  } catch (e: any) {
    notify(errMsg(e), false)
  } finally {
    loading.value = false
  }
}

async function applyConfig() {
  if (!deviceId.value || !configText.value) return
  applying.value = true
  try {
    const r: any = await api('/api/admin/nginx/publish-config', {
      method: 'POST',
      body: {
        // 实测坑：这里原本发的是 { deviceId, config }，接口读的是 configText + scopeType/deviceIds，
        // 于是点「校验并下发」必然 400「configText 不能为空」；且只给 deviceId 不给 scopeType 时，
        // 旧逻辑会把它当成「全部终端」下发。本页是单设备编辑，必须显式声明 deviceIds。
        configText: configText.value,
        scopeType: 'deviceIds',
        deviceIds: [deviceId.value]
      }
    })
    if (r.code !== 0) throw new Error(r.message || '下发失败')
    notify('配置任务已创建，终端空闲时校验并应用（校验失败会保留原配置）')
  } catch (e: any) {
    notify(errMsg(e), false)
  } finally {
    applying.value = false
  }
}
</script>

<style scoped>
.page-head { display: flex; align-items: center; gap: 12px; margin-bottom: 16px; }
.page-head h1 { margin: 0; font-size: 20px; }
.page-head .muted { font-size: 13px; }

.cfg-card { width: 100%; }
.cfg-card :deep(.el-card__body) { padding: 14px 16px; }
.cfg-toolbar { display: flex; align-items: center; gap: 10px; margin-bottom: 12px; }
.cfg-editor :deep(.el-textarea__inner) {
  font-family: ui-monospace, Consolas, monospace;
  font-size: 12.5px;
  line-height: 1.6;
}
.muted { color: var(--muted, #94a3b8); }
</style>