<template>
  <div>
    <div class="page-head">
      <h1>发布程序升级</h1>
      <span class="muted">上传升级包并选择范围；任务创建后按终端的空闲门控执行</span>
      <span style="flex: 1"></span>
      <el-button @click="navigateTo('/upgrade')">返回列表</el-button>
    </div>

    <el-card shadow="never" class="pub-card">
      <el-form label-width="110px" class="pub-form">
        <el-form-item label="版本号" required class="half">
          <el-input v-model="form.version" placeholder="如 2.1.2（必须大于线上版本）" />
        </el-form-item>

        <el-form-item label="强更" class="half">
          <div style="display: flex; align-items: center; gap: 10px;">
            <el-switch v-model="form.forceUpgrade" />
            <span class="muted" style="font-size: 12px;">开启后忽略版本比较与时间窗（仍需 scope）</span>
          </div>
        </el-form-item>

        <el-form-item label="升级包" required class="full">
          <el-upload
            :show-file-list="false"
            :http-request="doUpload"
            accept=".zip"
            drag
            style="width: 100%;"
          >
            <div v-if="!pkg" style="padding: 18px 0;">
              <div>点击或拖拽 zip 包到此处上传（≤512MiB）</div>
              <div class="muted" style="font-size: 12px; margin-top: 4px;">服务端会校验 ZIP 结构并计算 SHA-256</div>
            </div>
            <div v-else style="padding: 10px 0; text-align: left;">
              <div>
                已上传：<b>{{ pkg.name }}</b>
                <el-tag size="small" type="success" style="margin-left: 8px;">{{ fmtSize(pkg.size) }}</el-tag>
              </div>
              <div class="muted mono" style="font-size: 12px; margin-top: 4px;">SHA-256: {{ pkg.sha256 }}</div>
              <el-button link type="primary" size="small" style="margin-top: 4px;" @click.stop="resetPkg">重新选择</el-button>
            </div>
          </el-upload>
        </el-form-item>

        <el-form-item label="发布范围" required class="full">
          <el-radio-group v-model="form.scopeType">
            <el-radio-button value="deviceIds">指定设备</el-radio-button>
            <el-radio-button value="groups">按分组</el-radio-button>
            <el-radio-button value="all">全部终端</el-radio-button>
          </el-radio-group>
        </el-form-item>

        <el-form-item v-if="form.scopeType === 'deviceIds'" label="选择设备" class="full">
          <el-select v-model="form.deviceIds" multiple filterable placeholder="搜索并选择设备" style="width: 100%;">
            <el-option v-for="d in devices" :key="d.deviceId" :value="d.deviceId" :label="`${d.deviceName || d.deviceId}（${d.deviceId}）`" />
          </el-select>
        </el-form-item>

        <el-form-item v-if="form.scopeType === 'groups'" label="选择分组" class="full">
          <el-select v-model="form.groups" multiple placeholder="选择分组" style="width: 100%;">
            <el-option v-for="g in groupNames" :key="g" :value="g" :label="g" />
          </el-select>
        </el-form-item>

        <el-form-item label="执行时间窗" class="full">
          <div style="display: flex; gap: 8px; align-items: center;">
            <el-date-picker v-model="form.windowStart" type="datetime" placeholder="最早（可选）" style="width: 200px;" />
            <span class="muted">至</span>
            <el-date-picker v-model="form.windowEnd" type="datetime" placeholder="最晚（可选）" style="width: 200px;" />
          </div>
          <div class="muted" style="font-size: 12px; margin-top: 4px;">留空 = 不限时间；强更任务在窗口内执行</div>
        </el-form-item>

        <el-form-item label="发布说明" class="full">
          <el-input v-model="form.releaseNote" type="textarea" :rows="3" maxlength="200" show-word-limit placeholder="给运维看的一句话说明" />
        </el-form-item>
      </el-form>

      <div style="display: flex; justify-content: flex-end; gap: 10px; margin-top: 8px;">
        <el-button @click="navigateTo('/upgrade')">取消</el-button>
        <el-button type="primary" :loading="busy" :disabled="!canSubmit" @click="submit">创建升级任务</el-button>
      </div>
    </el-card>
  </div>
</template>

<script setup lang="ts">
import { errText } from '~/composables/useApi'
useHead({ title: '发布程序升级' })

const { notify } = useToast()
const api = (useNuxtApp() as any).$api as any

definePageMeta({ help: '上传升级包并创建升级任务。任务创建后由终端在空闲时执行；强更任务忽略时间窗立即执行。' })

const form = reactive({
  version: '',
  releaseNote: '',
  scopeType: 'deviceIds' as 'deviceIds' | 'groups' | 'all',
  deviceIds: [] as string[],
  groups: [] as string[],
  forceUpgrade: false,
  windowStart: '',
  windowEnd: ''
})

const pkg = ref<{ name: string; packageUrl: string; sha256: string; size: number } | null>(null)
const uploading = ref(false)
const busy = ref(false)

const { data: devicesData } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: api })
const { data: groupNamesData } = await useFetch<any>('/api/admin/devices/groups', { default: () => null, $fetch: api })

const devices = computed<any[]>(() => devicesData.value?.data?.devices ?? [])
const groupNames = computed<string[]>(() => groupNamesData.value?.data ?? [])

const canSubmit = computed(() => {
  return !!(form.version.trim() && pkg.value && (form.scopeType === 'all' || form.deviceIds.length || form.groups.length))
})

function fmtSize(n: any) {
  const v = Number(n ?? 0)
  return v > 0 ? `${(v / 1024 / 1024).toFixed(2)} MB` : '未知大小'
}

function resetPkg() {
  pkg.value = null
}

async function doUpload(opt: any) {
  const file = opt?.file
  if (!file) return
  uploading.value = true
  try {
    const fd = new FormData()
    fd.append('file', file, file.name)
    const r: any = await api('/api/admin/upgrade/upload', { method: 'POST', body: fd })
    const d = r?.data ?? r
    pkg.value = { name: file.name, packageUrl: d.packageUrl, sha256: d.sha256, size: d.size ?? file.size }
    notify('升级包已上传')
  } catch (e: any) {
    notify(errText(e, '上传失败'), false)
  } finally {
    uploading.value = false
  }
}

function toIso(v: any): string | undefined {
  if (!v) return undefined
  const d = v instanceof Date ? v : new Date(v)
  return Number.isNaN(d.getTime()) ? undefined : d.toISOString()
}

async function submit() {
  if (!pkg.value) { notify('请先上传升级包', false); return }
  busy.value = true
  try {
    const payload: Record<string, any> = {
      version: form.version.trim(),
      packageUrl: pkg.value.packageUrl,
      sha256: pkg.value.sha256,
      size: pkg.value.size,
      scopeType: form.scopeType,
      forceUpgrade: form.forceUpgrade,
      releaseNote: form.releaseNote
    }
    if (form.scopeType === 'deviceIds') payload.deviceIds = form.deviceIds
    if (form.scopeType === 'groups') payload.groups = form.groups
    const ws = toIso(form.windowStart)
    const we = toIso(form.windowEnd)
    if (ws) payload.windowStart = ws
    if (we) payload.windowEnd = we

    const r: any = await api('/api/admin/upgrade/publish', { method: 'POST', body: payload })
    if (r.code !== 0) throw new Error(r.message || '发布失败')
    notify(`升级任务 ${r?.data?.id ?? ''} 已创建`)
    navigateTo('/upgrade')
  } catch (e: any) {
    notify(errText(e, '发布失败'), false)
  } finally {
    busy.value = false
  }
}
</script>

<style scoped>
.page-head { display: flex; align-items: center; gap: 12px; margin-bottom: 16px; }
.page-head h1 { margin: 0; font-size: 20px; }
.page-head .muted { font-size: 13px; }
.mono { font-family: ui-monospace, monospace; }
.muted { color: var(--muted, #94a3b8); }
</style>
<style scoped>
/* 铺满全宽 + 双列表单：短字段并排，长字段独占一行 */
.pub-card { width: 100%; }
.pub-form { display: grid; grid-template-columns: 1fr 1fr; column-gap: 28px; }
.pub-form :deep(.el-form-item.full) { grid-column: 1 / -1; }
</style>
