<script setup lang="ts">
useHead({ title: '终端配置 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { toast, notify } = useToast()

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

function emptyValue(spec: any) {
  return spec.type === 'bool' ? false : ''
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
</script>

<template>
  <div>
    <p class="page-sub">
      集中管控终端主程序与插件的配置项。终端在每次开机、程序版本变更后（以及运行期轮询）主动拉取，
      按「设备覆盖 &gt; 全局默认 &gt; 本地配置」逐键合并；控制中心未下发的项由终端使用本地值，且不会改写终端本地配置文件。
    </p>

    <div class="card">
      <h2>终端配置</h2>
      <div class="toolbar">
        <label class="muted">下发对象</label>
        <select v-model="scope">
          <option value="global">全局默认值（所有终端）</option>
          <option value="device">按设备覆盖</option>
        </select>
        <select v-if="scope === 'device'" v-model="selectedDevice">
          <option value="">请选择设备</option>
          <option v-for="d in devices" :key="d.deviceId" :value="d.deviceId">
            {{ d.deviceName || d.deviceId }}
          </option>
        </select>
        <span class="badge info">配置版本 v{{ version }}</span>
        <span class="spacer" />
        <button class="btn ghost" @click="refreshConfig()">刷新</button>
      </div>

      <p class="muted" style="margin-top: -6px">
        {{
          scope === 'global'
            ? '下发到全局默认值，所有终端生效；未下发的项由终端使用本地配置。任一配置项增/改/删后版本号自增，终端据此重新拉取。'
            : '覆盖项仅对该设备生效，优先于全局默认值；取消覆盖后回落全局值（若有）或终端本地配置。'
        }}
      </p>

      <div v-if="scope === 'device' && !selectedDevice" class="empty">请选择设备后设置覆盖项</div>
      <template v-else>
        <div v-for="group in groups" :key="group">
          <h3 class="group-title">{{ group }}</h3>
          <div v-for="spec in keysOfGroup(group)" :key="spec.key" class="cfg-row">
            <div class="cfg-label">
              <span>{{ spec.label }}</span>
              <code class="mono muted">{{ spec.key }}</code>
            </div>
            <div class="cfg-input">
              <select v-if="spec.type === 'bool'" v-model="activeDraft[spec.key]">
                <option :value="true">开启</option>
                <option :value="false">关闭</option>
              </select>
              <input
                v-else-if="spec.type === 'int'"
                v-model="activeDraft[spec.key]"
                type="number"
                :min="spec.min"
                :max="spec.max"
              />
              <input v-else v-model="activeDraft[spec.key]" type="text" :maxlength="spec.maxLength" />
              <span v-if="spec.type === 'int'" class="muted range">范围 {{ spec.min }}~{{ spec.max }}</span>
            </div>
            <div class="cfg-state">
              <span class="badge" :class="activeSet(spec.key) ? 'ok' : 'off'">
                {{
                  scope === 'global'
                    ? (activeSet(spec.key) ? '已下发' : '未下发')
                    : (activeSet(spec.key) ? '已覆盖' : '未覆盖')
                }}
              </span>
              <span v-if="scope === 'device'" class="muted">
                全局：{{ hasGlobal(spec.key) ? globalConfig[spec.key] : '未下发（走本地）' }}
              </span>
              <span v-if="isWarnValue(spec, activeDraft[spec.key])" class="badge warn">该端口与主程序冲突</span>
            </div>
            <div class="cfg-actions">
              <button class="btn ghost small" :disabled="busy === spec.key" @click="saveActive(spec)">
                {{ scope === 'global' ? '下发' : '覆盖' }}
              </button>
              <button class="btn ghost small" :disabled="busy === spec.key || !activeSet(spec.key)" @click="resetActive(spec)">
                {{ scope === 'global' ? '回退本地' : '取消覆盖' }}
              </button>
            </div>
          </div>
        </div>
      </template>
    </div>

    <AppToast :text="toast.text" :ok="toast.ok" />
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
