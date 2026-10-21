<script setup lang="ts">
definePageMeta({ keepalive: true, help: '终端设备运行状态总览，数据来自终端定时状态上报。' })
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

const statCards = computed(() => [
  { label: '注册终端', value: stats.value.total, color: 'var(--text)' },
  { label: '在线', value: stats.value.online, color: 'var(--ok)' },
  { label: '离线', value: stats.value.total - stats.value.online, color: 'var(--err)' },
  { label: '硬件告警终端', value: stats.value.alert, color: 'var(--text)' }
])

/** 模块状态 → el-tag 类型 */
const moduleTagType: Record<string, 'success' | 'warning' | 'danger' | 'info'> = {
  online: 'success',
  warning: 'warning',
  error: 'danger'
}

const moduleLabel = (m: any) => {
  const map: Record<string, string> = { online: '正常', warning: '告警', error: '异常' }
  return `${m.name}·${map[m.status] ?? m.status}`
}
</script>

<template>
  <div>
    <el-row :gutter="16" class="stat-row">
      <el-col v-for="s in statCards" :key="s.label" :xs="12" :sm="12" :md="6">
        <el-card shadow="never" class="stat-card">
          <div class="stat-num" :style="{ color: s.color }">{{ s.value }}</div>
          <div class="stat-label">{{ s.label }}</div>
        </el-card>
      </el-col>
    </el-row>

    <el-card shadow="never">
      <template #header>
        <div class="card-head">
          <span>终端最新状态</span>
          <span style="flex: 1"></span>
          <el-button size="small" @click="refresh()">刷新</el-button>
        </div>
      </template>

      <el-table :data="devices" size="small" stripe scrollbar-always-on empty-text="暂无终端上报数据，等待自助机接入…">
        <el-table-column label="名称" min-width="200" show-overflow-tooltip>
          <template #default="{ row }">{{ deviceLabel(row) }}</template>
        </el-table-column>
        <el-table-column label="设备 ID" min-width="220" show-overflow-tooltip>
          <template #default="{ row }">
            <el-link
              class="id-link"
              type="primary"
              underline="never"
              :title="row.deviceId"
              @click="navigateTo(`/devices/${row.deviceId}`)"
            >
              {{ row.deviceId }}
            </el-link>
          </template>
        </el-table-column>
        <el-table-column label="在线" width="90">
          <template #default="{ row }">
            <el-tag size="small" :type="row.online ? 'success' : 'info'" effect="plain">
              {{ row.online ? '在线' : '离线' }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="版本" width="110">
          <template #default="{ row }">
            <span class="mono">v{{ row.appVersion || '-' }}</span>
          </template>
        </el-table-column>
        <el-table-column label="最近上报" width="180">
          <template #default="{ row }">
            <span class="muted">{{ fmtTime(row.lastSeen) }}</span>
          </template>
        </el-table-column>
        <el-table-column label="硬件模块状态" min-width="260">
          <template #default="{ row }">
            <el-tag
              v-for="m in row.modules ?? []"
              :key="m.name"
              size="small"
              effect="plain"
              :type="moduleTagType[m.status] ?? 'info'"
              style="margin: 2px 6px 2px 0"
            >{{ moduleLabel(m) }}</el-tag>
            <span v-if="!(row.modules ?? []).length" class="muted">暂无</span>
          </template>
        </el-table-column>
      </el-table>
    </el-card>
  </div>
</template>

<style scoped>
.stat-row { margin-bottom: 16px; }
.stat-card { margin-bottom: 8px; }
.stat-card :deep(.el-card__body) { padding: 16px 18px; }
.stat-num { font-size: 26px; font-weight: 700; line-height: 1.2; }
.stat-label { margin-top: 4px; font-size: 13px; color: var(--muted, #94a3b8); }
.card-head { display: flex; align-items: center; }
/*
 * 38 位设备 ID 在 220px 列里放不下。show-overflow-tooltip 只给 td 里的 .cell 上了
 * nowrap + ellipsis，可文字真正所在的盒子是 el-link 内部的 .el-link__inner
 * （EP 默认是 inline-flex 的原子盒），省略号画不出来 —— 表现为「尾巴几位被硬切掉，
 * 既没省略号也没提示」。这里把链接改成块级、内部 .el-link__inner 改成会截断的块，
 * 全量 ID 交给 show-overflow-tooltip 的悬停提示。
 */
.id-link { display: block; }
.id-link :deep(.el-link__inner) {
  display: block;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
</style>