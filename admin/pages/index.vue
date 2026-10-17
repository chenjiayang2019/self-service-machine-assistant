<script setup lang="ts">
definePageMeta({ keepalive: true , help: '终端设备运行状态总览，数据来自终端定时状态上报。'})
import { deviceLabel, fmtTime } from '~/composables/useFormat'

const { $api } = useNuxtApp()
const { data, refresh } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: $api })

useHead({ title: '概览 - 自助机后台管理系统' })

const devices = computed<any[]>(() => data.value?.data?.devices ?? [])
const stats = computed(() => ({
  total: data.value?.data?.total ?? 0,
  online: data.value?.data?.online ?? 0,
  alert: devices.value.filter((d: any) =>
    d.modules?.some((m: any) => m.status === 'warning' || m.status === 'error')
  ).length
}))
</script>

<template>
  <div>

    <div class="stat-grid">
      <div class="stat"><div class="num">{{ stats.total }}</div><div class="label">注册终端</div></div>
      <div class="stat"><div class="num" style="color: var(--ok)">{{ stats.online }}</div><div class="label">在线</div></div>
      <div class="stat"><div class="num" style="color: var(--err)">{{ stats.total - stats.online }}</div><div class="label">离线</div></div>
      <div class="stat"><div class="num">{{ stats.alert }}</div><div class="label">硬件告警终端</div></div>
    </div>

    <div class="card">
      <div class="toolbar">
        <h2 style="margin: 0">终端最新状态</h2>
        <span class="spacer" />
        <button class="btn ghost" @click="refresh()">刷新</button>
      </div>
      <div v-if="devices.length" class="table-wrap">
        <table class="table">
          <thead>
            <tr>
              <th>名称</th><th>设备 ID</th><th>在线</th><th>版本</th><th>最近上报</th><th>硬件模块状态</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="d in devices" :key="d.deviceId">
              <td>{{ deviceLabel(d) }}</td>
              <td><NuxtLink :to="`/devices/${d.deviceId}`" class="mono" style="color: var(--primary)">{{ d.deviceId }}</NuxtLink></td>
              <td><StatusBadge :status="d.online ? 'online' : 'offline'" /></td>
              <td class="mono">v{{ d.appVersion || '-' }}</td>
              <td class="muted">{{ fmtTime(d.lastSeen) }}</td>
              <td>
                <StatusBadge
                  v-for="m in d.modules"
                  :key="m.name"
                  :status="m.status"
                  :label="`${m.name}·${m.status === 'warning' ? '告警' : m.status === 'error' ? '异常' : m.status === 'online' ? '正常' : m.status}`"
                  style="margin-right: 6px"
                />
                <span v-if="!d.modules?.length" class="muted">暂无</span>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="empty">暂无终端上报数据，等待自助机接入…</div>
    </div>
  </div>
</template>
