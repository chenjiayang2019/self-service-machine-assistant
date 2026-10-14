<script setup lang="ts">
const route = useRoute()
const { $api } = useNuxtApp()
const deviceId = computed(() => String(route.params.id))
const { data, refresh } = await useFetch<any>(() => `/api/admin/devices/${deviceId.value}`, { default: () => null, $fetch: $api })

useHead({ title: '设备详情 - 自助机后台管理系统' })

const statusBadge = (s: string) =>
  s === 'online' ? 'ok' : s === 'warning' ? 'warn' : s === 'error' ? 'err' : 'off'
const statusText = (s: string) =>
  ({ online: '在线', offline: '离线', warning: '告警', error: '异常' } as any)[s] ?? s
</script>

<template>
  <div>
    <h1 class="page-title">设备详情</h1>
    <p class="page-sub mono">{{ deviceId }}</p>

    <div v-if="data?.data" class="card">
      <h2>基本信息</h2>
      <table class="table">
        <tbody>
          <tr><td style="width: 140px; color: var(--text-2)">当前版本</td><td class="mono">v{{ data.data.appVersion || '-' }}</td></tr>
          <tr><td style="color: var(--text-2)">在线状态</td><td><span class="badge" :class="data.data.online ? 'ok' : 'off'">{{ data.data.online ? '在线' : '离线' }}</span></td></tr>
          <tr><td style="color: var(--text-2)">首次接入</td><td>{{ new Date(data.data.firstSeen).toLocaleString() }}</td></tr>
          <tr><td style="color: var(--text-2)">最近上报</td><td>{{ new Date(data.data.lastSeen).toLocaleString() }}</td></tr>
          <tr v-if="data.data.latest?.system">
            <td style="color: var(--text-2)">系统资源</td>
            <td class="muted">
              CPU {{ data.data.latest.system.cpuUsage ?? '-' }}% ·
              内存 {{ data.data.latest.system.memUsage ?? '-' }}% ·
              磁盘剩余 {{ data.data.latest.system.diskFreeGB ?? '-' }}GB ·
              运行 {{ Math.round((data.data.latest.system.uptimeSec ?? 0) / 3600) }}h
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <div v-if="data?.data" class="card">
      <h2>近期上报历史（最新在前）</h2>
      <table class="table">
        <thead>
          <tr><th>时间</th><th>Seq</th><th>模块状态</th></tr>
        </thead>
        <tbody>
          <tr v-for="(h, i) in data.data.history.slice(0, 50)" :key="i">
            <td class="muted">{{ new Date(h.timestamp).toLocaleString() }}</td>
            <td>{{ h.seq }}</td>
            <td>
              <span v-for="m in h.modules" :key="m.name" class="badge" :class="statusBadge(m.status)" style="margin-right: 6px">
                {{ m.name }}·{{ statusText(m.status) }}
              </span>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <div v-if="data && data.code === 404" class="card empty">设备不存在</div>
  </div>
</template>
