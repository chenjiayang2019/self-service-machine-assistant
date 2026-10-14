<script setup lang="ts">
const { $api } = useNuxtApp()
const { data, refresh } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: $api })

useHead({ title: '设备台账 - 自助机后台管理系统' })
</script>

<template>
  <div>
    <h1 class="page-title">设备台账</h1>
    <p class="page-sub">全部注册终端及其实时状态。</p>

    <div class="card">
      <table v-if="(data?.data?.devices ?? []).length" class="table">
        <thead>
          <tr>
            <th>设备 ID</th><th>在线</th><th>版本</th><th>分组</th>
            <th>首次接入</th><th>最近上报</th><th>上报条数</th><th></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="d in data.data.devices" :key="d.deviceId">
            <td class="mono">{{ d.deviceId }}</td>
            <td><span class="badge" :class="d.online ? 'ok' : 'off'">{{ d.online ? '在线' : '离线' }}</span></td>
            <td class="mono">v{{ d.appVersion || '-' }}</td>
            <td>{{ d.group || '-' }}</td>
            <td class="muted">{{ new Date(d.firstSeen).toLocaleString() }}</td>
            <td class="muted">{{ new Date(d.lastSeen).toLocaleString() }}</td>
            <td>{{ d.reportCount }}</td>
            <td><NuxtLink :to="`/devices/${d.deviceId}`" style="color: var(--primary)">详情</NuxtLink></td>
          </tr>
        </tbody>
      </table>
      <div v-else class="empty">暂无设备</div>
    </div>
  </div>
</template>
