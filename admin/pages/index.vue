<script setup lang="ts">
const { $api } = useNuxtApp()
const { data, refresh } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: $api })

useHead({ title: '概览 - 自助机后台管理系统' })

const statusBadge = (s: string) =>
  s === 'online' ? 'ok' : s === 'warning' ? 'warn' : s === 'error' ? 'err' : 'off'
const statusText = (s: string) =>
  ({ online: '在线', offline: '离线', warning: '告警', error: '异常' } as any)[s] ?? s
</script>

<template>
  <div>
    <h1 class="page-title">概览</h1>
    <p class="page-sub">终端设备运行状态总览，数据来自终端定时状态上报。</p>

    <div class="stat-grid">
      <div class="stat"><div class="num">{{ data?.data?.total ?? 0 }}</div><div class="label">注册终端</div></div>
      <div class="stat"><div class="num" style="color: var(--ok)">{{ data?.data?.online ?? 0 }}</div><div class="label">在线</div></div>
      <div class="stat"><div class="num" style="color: var(--err)">{{ (data?.data?.total ?? 0) - (data?.data?.online ?? 0) }}</div><div class="label">离线</div></div>
      <div class="stat"><div class="num">{{ (data?.data?.devices ?? []).filter((d: any) => d.modules?.some((m: any) => m.status === 'warning' || m.status === 'error')).length }}</div><div class="label">硬件告警终端</div></div>
    </div>

    <div class="card">
      <h2>终端最新状态</h2>
      <table v-if="(data?.data?.devices ?? []).length" class="table">
        <thead>
          <tr>
            <th>设备 ID</th><th>在线</th><th>版本</th><th>最近上报</th><th>硬件模块状态</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="d in data.data.devices" :key="d.deviceId">
            <td><NuxtLink :to="`/devices/${d.deviceId}`" class="mono" style="color: var(--primary)">{{ d.deviceId }}</NuxtLink></td>
            <td><span class="badge" :class="d.online ? 'ok' : 'off'">{{ d.online ? '在线' : '离线' }}</span></td>
            <td class="mono">v{{ d.appVersion || '-' }}</td>
            <td class="muted">{{ new Date(d.lastSeen).toLocaleString() }}</td>
            <td>
              <span v-for="m in d.modules" :key="m.name" class="badge" :class="statusBadge(m.status)" style="margin-right: 6px">
                {{ m.name }}·{{ statusText(m.status) }}
              </span>
              <span v-if="!d.modules?.length" class="muted">暂无</span>
            </td>
          </tr>
        </tbody>
      </table>
      <div v-else class="empty">暂无终端上报数据，等待自助机接入…</div>
    </div>
  </div>
</template>
