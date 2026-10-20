<script setup lang="ts">
definePageMeta({
  keepalive: true,
  // 说明改为标题后的「?」悬浮展示，不再占用页面正文空间
  help: '集中管控终端主程序与插件的配置项。终端在每次开机、程序版本变更后（以及运行期轮询）主动拉取，按「设备覆盖 > 全局默认 > 本地配置」逐键合并；控制中心未下发的项由终端使用本地值，且不会改写终端本地配置文件。'
})
useHead({ title: '终端配置 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { notify } = useToast()
const { confirm } = useConfirm()

const { data: configData, refresh: refreshConfig } = await useFetch<any>('/api/admin/config', { default: () => null, $fetch: $api })
const { data: devicesData } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: $api })

const version = computed(() => configData.value?.data?.version ?? 0)
const groups = computed<string[]>(() => configData.value?.data?.schema?.groups ?? [])
const schemaKeys = computed<any[]>(() => configData.value?.data?.schema?.keys ?? [])
const globalConfig = computed<Record<string, any>>(() => configData.value?.data?.global ?? {})
const deviceConfigs = computed<Record<string, Record<string, any>>>(() => configData.value?.data?.devices ?? {})
const devices = computed<any[]>(() => devicesData.value?.data?.devices ?? [])

const selectedDevice = ref('')
const deviceOverrides = computed<Record<string, any>>(() =>
  selectedDevice.value ? deviceConfigs.value[selectedDevice.value] ?? {} : {}
)

const keysOfGroup = (group: string) => schemaKeys.value.filter(spec => spec.group === group)

const hasGlobal = (key: string) => Object.prototype.hasOwnProperty.call(globalConfig.value, key)
const hasDevice = (key: string) => Object.prototype.hasOwnProperty.call(deviceOverrides.value, key)

function errText(err: any, fallback: string) {
  return err?.data?.message ?? err?.message ?? fallback
}

// ---------- 全局默认值表单 ----------
const draft = reactive<Record<string, any>>({})

/** 未设置占位值：统一用空串（布尔也保留「未设置」态，避免未填的布尔被误当成 false 下发） */
function emptyValue(_spec: any) {
  return ''
}

function syncDraft() {
  for (const spec of schemaKeys.value) {
    const current = globalConfig.value[spec.key]
    draft[spec.key] = current === undefined ? emptyValue(spec) : current
  }
}
watch(configData, syncDraft, { immediate: true })

function isWarnValue(spec: any, value: any) {
  return Array.isArray(spec.warnValues) && spec.warnValues.includes(Number(value))
}

const busy = ref('')

async function saveGlobal(spec: any) {
  busy.value = spec.key
  try {
    const value = spec.type === 'int' ? Number(draft[spec.key]) : draft[spec.key]
    const res = await $api<any>('/api/admin/config/set', {
      method: 'POST',
      body: { scope: 'global', key: spec.key, value }
    })
    if (res.code === 0) {
      notify(`「${spec.label}」已下发为全局值（配置版本 v${res.data.version}）`)
      await refreshConfig()
    } else {
      notify(res.message || '下发失败', false)
    }
  } catch (err: any) {
    notify(errText(err, '下发失败'), false)
  } finally {
    busy.value = ''
  }
}

async function resetGlobal(spec: any) {
  busy.value = spec.key
  try {
    const res = await $api<any>('/api/admin/config/delete', {
      method: 'POST',
      body: { scope: 'global', key: spec.key }
    })
    if (res.code === 0) {
      notify(`「${spec.label}」全局值已删除，终端将回退本地配置（配置版本 v${res.data.version}）`)
      await refreshConfig()
    } else {
      notify(res.message || '删除失败', false)
    }
  } catch (err: any) {
    notify(errText(err, '删除失败'), false)
  } finally {
    busy.value = ''
  }
}

// ---------- 按设备覆盖表单 ----------
const deviceDraft = reactive<Record<string, any>>({})

function syncDeviceDraft() {
  for (const spec of schemaKeys.value) {
    const current = deviceOverrides.value[spec.key]
    deviceDraft[spec.key] = current === undefined ? emptyValue(spec) : current
  }
}
watch([selectedDevice, configData], syncDeviceDraft, { immediate: true })

async function saveDevice(spec: any) {
  if (!selectedDevice.value) return
  busy.value = spec.key
  try {
    const value = spec.type === 'int' ? Number(deviceDraft[spec.key]) : deviceDraft[spec.key]
    const res = await $api<any>('/api/admin/config/set', {
      method: 'POST',
      body: { scope: 'device', deviceId: selectedDevice.value, key: spec.key, value }
    })
    if (res.code === 0) {
      notify(`已为设备覆盖「${spec.label}」（配置版本 v${res.data.version}）`)
      await refreshConfig()
    } else {
      notify(res.message || '下发失败', false)
    }
  } catch (err: any) {
    notify(errText(err, '下发失败'), false)
  } finally {
    busy.value = ''
  }
}

async function resetDevice(spec: any) {
  if (!selectedDevice.value) return
  busy.value = spec.key
  try {
    const res = await $api<any>('/api/admin/config/delete', {
      method: 'POST',
      body: { scope: 'device', deviceId: selectedDevice.value, key: spec.key }
    })
    if (res.code === 0) {
      notify(`已移除设备覆盖「${spec.label}」（配置版本 v${res.data.version}）`)
      await refreshConfig()
    } else {
      notify(res.message || '删除失败', false)
    }
  } catch (err: any) {
    notify(errText(err, '删除失败'), false)
  } finally {
    busy.value = ''
  }
}

// ---------- 下发对象切换（全局默认值 / 按设备覆盖，共用同一张表单） ----------
const scope = ref<'global' | 'device'>('global')

/** 当前下发对象对应的表单草稿：全局 → draft，设备 → deviceDraft */
const activeDraft = computed<Record<string, any>>(() => (scope.value === 'global' ? draft : deviceDraft))

/** 当前下发对象下该项是否已设置 */
const activeSet = (key: string) => (scope.value === 'global' ? hasGlobal(key) : hasDevice(key))

async function saveActive(spec: any) {
  if (scope.value === 'global') await saveGlobal(spec)
  else await saveDevice(spec)
}

async function resetActive(spec: any) {
  if (scope.value === 'global') await resetGlobal(spec)
  else await resetDevice(spec)
}

// ---------- 总的下发：一次提交整张表单 ----------
/** 该项是否填了「可下发」的取值（空串=未设置；字符串需非空才纳入批量下发） */
function draftMeaningful(spec: any) {
  const v = activeDraft.value[spec.key]
  if (spec.type === 'bool') return v === true || v === false
  if (spec.type === 'int') return v !== '' && v !== null && v !== undefined && !Number.isNaN(Number(v))
  return typeof v === 'string' && v.length > 0
}

/** 单行「下发」是否可点：字符串允许留空（用于强制清空），布尔/整数须先选/填有效值 */
function rowDispatchable(spec: any) {
  return spec.type === 'string' ? true : draftMeaningful(spec)
}

const batchBusy = ref(false)

async function dispatchAll() {
  const items: Record<string, any> = {}
  for (const spec of schemaKeys.value) {
    if (!draftMeaningful(spec)) continue
    const raw = activeDraft.value[spec.key]
    items[spec.key] = spec.type === 'int' ? Number(raw) : raw
  }
  const count = Object.keys(items).length
  if (count === 0) {
    notify('表单里没有已填写/已选择的项，请先填好取值再点总的下发', false)
    return
  }

  const targetLabel = scope.value === 'global'
    ? '全局默认值（所有终端）'
    : (devices.value.find((d: any) => d.deviceId === selectedDevice.value)?.deviceName || selectedDevice.value || '所选设备')
  if (!(await confirm(`确认把 ${count} 项配置统一下发到「${targetLabel}」？\n（显示「未设置」的项不会下发）`, '批量下发配置'))) return

  batchBusy.value = true
  try {
    const res = await $api<any>('/api/admin/config/batch', {
      method: 'POST',
      body: {
        scope: scope.value,
        deviceId: scope.value === 'device' ? selectedDevice.value : undefined,
        items
      }
    })
    if (res.code === 0) {
      notify(`已统一下发 ${res.data.count} 项（配置版本 v${res.data.version}）`)
      await refreshConfig()
    } else {
      notify(res.message || '总的下发失败', false)
    }
  } catch (err: any) {
    notify(errText(err, '总的下发失败'), false)
  } finally {
    batchBusy.value = false
  }
}
</script>

<template>
  <div>
    <el-card shadow="never">
      <template #header>
        <div class="card-head">
          <span>终端配置</span>
          <span style="flex: 1"></span>
          <el-select v-model="scope" style="width: 210px;">
            <el-option value="global" label="全局默认值（所有终端）" />
            <el-option value="device" label="按设备覆盖" />
          </el-select>
          <el-select v-if="scope === 'device'" v-model="selectedDevice" filterable placeholder="请选择设备" style="width: 260px;">
            <el-option v-for="d in devices" :key="d.deviceId" :value="d.deviceId" :label="d.deviceName || d.deviceId" />
          </el-select>
          <el-tag size="small" effect="plain" type="primary">配置版本 v{{ version }}</el-tag>
          <el-button type="primary" :loading="batchBusy" :disabled="scope === 'device' && !selectedDevice" @click="dispatchAll">
            {{ batchBusy ? '下发中…' : '总的下发' }}
          </el-button>
          <el-button @click="refreshConfig()">刷新</el-button>
        </div>
      </template>

      <el-alert type="info" :closable="false" show-icon style="margin-bottom: 12px;">
        <template #title>
          {{ scope === 'global'
            ? '下发到全局默认值，所有终端生效；未下发的项由终端使用本地配置。任一配置项增/改/删后版本号自增，终端据此重新拉取。'
            : '覆盖项仅对该设备生效，优先于全局默认值；取消覆盖后回落全局值（若有）或终端本地配置。' }}
        </template>
        <div style="font-size: 12px; margin-top: 4px;">
          <strong>总的下发</strong>：把本表单里<strong>已填/已选</strong>的项一次性提交（单次请求，配置版本只 +1）；
          显示「未设置」的项不参与、保持原状。需要把字符串项<strong>强制清空</strong>时，请用该行的按钮。
        </div>
      </el-alert>

      <el-empty v-if="scope === 'device' && !selectedDevice" description="请选择设备后设置覆盖项" :image-size="80" />
      <template v-else>
        <div v-for="group in groups" :key="group">
          <div class="group-title">{{ group }}</div>
          <el-table :data="keysOfGroup(group)" size="small">
            <el-table-column label="配置项" min-width="250">
              <template #default="{ row: spec }">
                <div class="cfg-label">
                  <span>{{ spec.label }}</span>
                  <code class="mono muted">{{ spec.key }}</code>
                  <div v-if="spec.hint" class="cfg-hint">{{ spec.hint }}</div>
                </div>
              </template>
            </el-table-column>
            <el-table-column label="值" min-width="250">
              <template #default="{ row: spec }">
                <el-select v-if="spec.type === 'bool'" v-model="activeDraft[spec.key]" style="width: 150px;">
                  <el-option value="" label="未设置" />
                  <el-option :value="true" label="开启" />
                  <el-option :value="false" label="关闭" />
                </el-select>
                <el-input
                  v-else
                  v-model="activeDraft[spec.key]"
                  :type="spec.type === 'int' ? 'number' : 'text'"
                  :maxlength="spec.type === 'int' ? undefined : spec.maxLength"
                  style="width: 170px;"
                />
                <span v-if="spec.type === 'int'" class="muted range">范围 {{ spec.min }}~{{ spec.max }}</span>
              </template>
            </el-table-column>
            <el-table-column label="状态" min-width="210">
              <template #default="{ row: spec }">
                <el-tag size="small" effect="plain" :type="activeSet(spec.key) ? 'success' : 'info'">
                  {{ scope === 'global'
                    ? (activeSet(spec.key) ? '已下发' : '未下发')
                    : (activeSet(spec.key) ? '已覆盖' : '未覆盖') }}
                </el-tag>
                <span v-if="scope === 'device'" class="muted" style="margin-left: 8px; font-size: 12px;">
                  全局：{{ hasGlobal(spec.key) ? globalConfig[spec.key] : '未下发（走本地）' }}
                </span>
                <el-tag v-if="isWarnValue(spec, activeDraft[spec.key])" size="small" type="warning" effect="plain" style="margin-left: 8px;">
                  该端口与主程序冲突
                </el-tag>
              </template>
            </el-table-column>
            <el-table-column label="操作" width="200" align="right">
              <template #default="{ row: spec }">
                <el-button
                  size="small"
                  :loading="busy === spec.key"
                  :disabled="!rowDispatchable(spec)"
                  @click="saveActive(spec)"
                >{{ scope === 'global' ? '下发' : '覆盖' }}</el-button>
                <el-button
                  size="small"
                  :disabled="busy === spec.key || !activeSet(spec.key)"
                  @click="resetActive(spec)"
                >{{ scope === 'global' ? '回退本地' : '取消覆盖' }}</el-button>
              </template>
            </el-table-column>
          </el-table>
        </div>
      </template>
    </el-card>
  </div>
</template>

<style scoped>
.group-title {
  margin: 18px 0 6px;
  font-size: 13px;
  color: var(--muted);
  font-weight: 600;
}
.cfg-row {
  display: flex;
  align-items: center;
  gap: 12px;
  padding: 8px 0;
  border-bottom: 1px solid var(--border, #eee);
}
.cfg-label {
  flex: 1;
  min-width: 240px;
  display: flex;
  flex-direction: column;
  gap: 2px;
}
/* 配置项提示（生效时机 / 冲突警告等）：原先 schema 里已有 hint 但页面未渲染，导致用户看不到 */
.cfg-hint {
  font-size: 11.5px;
  color: #8a8a8a;
  line-height: 1.45;
  margin-top: 2px;
}
.cfg-input {
  display: flex;
  align-items: center;
  gap: 8px;
  min-width: 220px;
}
.cfg-state {
  display: flex;
  align-items: center;
  gap: 6px;
  min-width: 160px;
}
.cfg-actions {
  display: flex;
  gap: 6px;
}
.range {
  font-size: 12px;
}
</style>
<style scoped>
.card-head { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
</style>
