<template>
  <div>
    <div class="page-head">
      <h1>下发系统命令</h1>
      <span class="muted">命令仅在终端空闲时执行；重启与关机不可撤销</span>
      <span style="flex: 1"></span>
      <el-button @click="navigateTo('/system')">返回列表</el-button>
    </div>

    <el-card shadow="never" class="pub-card">
      <el-form label-width="110px" class="pub-form">
        <el-form-item label="命令" required class="full">
          <el-radio-group v-model="form.action">
            <el-radio-button value="restart-program">重启自助机程序</el-radio-button>
            <el-radio-button value="reboot">系统重启</el-radio-button>
            <el-radio-button value="shutdown">关机</el-radio-button>
          </el-radio-group>
          <div class="muted hint">
            {{ actionHint }}
            <span v-if="form.action !== 'restart-program'" class="danger-hint">· 需二次输入管理令牌</span>
          </div>
        </el-form-item>

        <el-form-item label="下发范围" required class="full">
          <el-radio-group v-model="form.scopeType">
            <el-radio-button value="deviceIds">指定设备</el-radio-button>
            <el-radio-button value="groups">按分组</el-radio-button>
            <el-radio-button value="all">全部终端</el-radio-button>
          </el-radio-group>
        </el-form-item>

        <el-form-item v-if="form.scopeType === 'deviceIds'" label="选择设备" class="full">
          <el-select
            v-model="form.deviceIds"
            multiple
            filterable
            placeholder="搜索并选择设备"
            style="width: 100%;"
          >
            <el-option
              v-for="d in devices"
              :key="d.deviceId"
              :value="d.deviceId"
              :label="`${d.deviceName || d.deviceId}（${d.deviceId}）`"
            />
          </el-select>
        </el-form-item>

        <el-form-item v-if="form.scopeType === 'groups'" label="选择分组" class="full">
          <el-select v-model="form.groups" multiple placeholder="选择分组" style="width: 100%;">
            <el-option v-for="g in groupNames" :key="g" :value="g" :label="g" />
          </el-select>
        </el-form-item>

        <el-form-item class="full">
          <el-alert type="warning" :closable="false" show-icon>
            <template #title>
              已在执行中的任务不会被重复命中（避免重启死循环）；命令下发后若终端一直不空闲，会持续等待
            </template>
          </el-alert>
        </el-form-item>
      </el-form>

      <div class="foot">
        <el-button @click="navigateTo('/system')">取消</el-button>
        <el-button type="danger" :loading="busy" :disabled="!canSubmit" @click="submit">
          确认下发
        </el-button>
      </div>
    </el-card>
  </div>
</template>

<script setup lang="ts">
import { errText } from '~/composables/useApi'
useHead({ title: '下发系统命令' })

definePageMeta({
  help: '向终端下发系统级命令（重启程序 / 系统重启 / 关机）。命令在终端空闲时执行，重启与关机不可撤销。'
})

const { notify } = useToast()
const { promptToken } = useConfirmToken()
const api = (useNuxtApp() as any).$api as any

const ACTIONS = {
  'restart-program': '重启自助机程序',
  reboot: '系统重启',
  shutdown: '关机'
} as const

const form = reactive({
  action: 'restart-program' as keyof typeof ACTIONS,
  scopeType: 'all' as 'deviceIds' | 'groups' | 'all',
  deviceIds: [] as string[],
  groups: [] as string[]
})

const busy = ref(false)

const { data: devicesData } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: api })
const { data: groupNamesData } = await useFetch<any>('/api/admin/devices/groups', { default: () => null, $fetch: api })

const devices = computed<any[]>(() => devicesData.value?.data?.devices ?? [])
const groupNames = computed<string[]>(() => groupNamesData.value?.data ?? [])

const actionHint = computed(() => {
  if (form.action === 'reboot') return '系统重启：终端整机重启，自助机服务随后自动拉起；执行中业务中断'
  if (form.action === 'shutdown') return '关机：终端关机后不会自动开机，需现场或远程带外方式开机'
  return '重启自助机程序：仅重启本程序，不重启整机；通常用于程序卡死时恢复'
})

const canSubmit = computed(() => {
  if (form.scopeType === 'all') return true
  if (form.scopeType === 'deviceIds') return form.deviceIds.length > 0
  return form.groups.length > 0
})

async function submit() {
  const label = ACTIONS[form.action]
  const scopeText =
    form.scopeType === 'all'
      ? '全部终端'
      : form.scopeType === 'deviceIds'
        ? `${form.deviceIds.length} 台指定终端`
        : `${form.groups.length} 个分组`

  // reboot / shutdown 不可逆：只弹**一个**令牌框。
  // 早先这里是「危险确认 + 令牌输入」两道，纯属让人多按一次——
  // 输入管理令牌本身就是最强的确认动作，警告信息合并进弹窗说明即可。
  const headers: Record<string, string> = {}
  if (form.action === 'reboot' || form.action === 'shutdown') {
    // 前端弹窗只是交互引导，真正的校验在服务端（绕过它直接调接口同样 403）
    const token = await promptToken(
      `即将对${scopeText}下发「${label}」。\n\n该操作不可撤销，执行期间业务会中断。\n` +
      (form.action === 'shutdown'
        ? '关机后终端不会自动开机，需现场或带外方式恢复。\n'
        : '终端会在重启完成后自动拉起自助机程序。\n') +
      '请输入管理令牌确认。',
      '二次验证 · 管理令牌'
    )
    if (!token) return
    headers['X-Confirm-Token'] = token
  }

  busy.value = true
  try {
    const payload: Record<string, any> = { action: form.action, scopeType: form.scopeType }
    if (form.scopeType === 'deviceIds') payload.deviceIds = form.deviceIds
    if (form.scopeType === 'groups') payload.groups = form.groups

    const r: any = await api('/api/admin/system/publish-command', { method: 'POST', body: payload, headers })
    if (r.code !== 0) throw new Error(r.message || '下发失败')
    notify(`已向${scopeText}下发「${label}」，终端空闲时执行`)
    navigateTo('/system')
  } catch (e: any) {
    notify(errText(e, '下发失败'), false)
  } finally {
    busy.value = false
  }
}
</script>

<style scoped>
.page-head { display: flex; align-items: center; gap: 12px; margin-bottom: 16px; }
.page-head h1 { margin: 0; font-size: 20px; }
.page-head .muted { font-size: 13px; }

.pub-card { width: 100%; }
.pub-form { display: grid; grid-template-columns: 1fr 1fr; column-gap: 28px; }
.pub-form :deep(.el-form-item.full) { grid-column: 1 / -1; }

.hint { font-size: 12px; margin-top: 6px; line-height: 1.5; }
.danger-hint { color: #dc2626; font-weight: 600; }
.foot { display: flex; justify-content: flex-end; gap: 10px; margin-top: 8px; }
.muted { color: var(--muted, #94a3b8); }
</style>
