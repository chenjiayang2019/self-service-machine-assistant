<script setup lang="ts">
definePageMeta({ keepalive: true , help: '记录后台管理系统上的<strong>所有写操作</strong>（下发配置 / 发布升级 / 下发命令 / 修改设备分组等）与鉴权失败事件，用于事后追溯。请求体不落库，仅记录动作、目标、结果、来源 IP 与耗时。'})
useHead({ title: '操作日志 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { toast, notify } = useToast()

const PAGE_SIZE = 20

const filters = reactive({ action: '', ok: '', keyword: '' })
const page = ref(1)
const items = ref<any[]>([])
const total = ref(0)
const actions = ref<string[]>([])
const loading = ref(false)

const totalPages = computed(() => Math.max(1, Math.ceil(total.value / PAGE_SIZE)))

async function load() {
  loading.value = true
  try {
    const res = await $api<any>('/api/admin/oplog', {
      query: {
        page: page.value,
        pageSize: PAGE_SIZE,
        action: filters.action || undefined,
        ok: filters.ok || undefined,
        keyword: filters.keyword || undefined
      }
    })
    if (res.code === 0) {
      items.value = res.data?.items ?? []
      total.value = res.data?.total ?? 0
      actions.value = res.data?.actions ?? []
    } else {
      notify(res.message || '加载失败', false)
    }
  } catch (err: any) {
    notify(err?.data?.message ?? err?.message ?? '加载失败', false)
  } finally {
    loading.value = false
  }
}

onMounted(load)

// 改筛选条件时回到第 1 页（page 变化由下面的 watch 触发加载，避免重复请求）
watch([() => filters.action, () => filters.ok, () => filters.keyword], () => {
  if (page.value !== 1) page.value = 1
  else load()
})
watch(page, load)

function fmtTime(iso: string) {
  if (!iso) return '-'
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return iso
  const p = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}:${p(d.getSeconds())}`
}

async function clearLogs() {
  const raw = window.prompt('清理多少天前的操作日志？（填 0 = 清空全部）', '90')
  if (raw === null) return
  const days = Number(raw)
  if (Number.isNaN(days)) {
    notify('请输入数字天数', false)
    return
  }
  const label = days > 0 ? `${days} 天前` : '全部'
  if (!window.confirm(`确认清理${label}的操作日志？此操作不可恢复。`)) return
  try {
    const res = await $api<any>('/api/admin/oplog/clear', { method: 'POST', body: { beforeDays: days } })
    if (res.code === 0) {
      notify(`已清理 ${res.data.deleted} 条操作日志`)
      page.value = 1
      await load()
    } else {
      notify(res.message || '清理失败', false)
    }
  } catch (err: any) {
    notify(err?.data?.message ?? err?.message ?? '清理失败', false)
  }
}
</script>

<template>
  <div>

    <div class="card">
      <h2>操作日志</h2>
      <div class="toolbar">
        <select v-model="filters.action">
          <option value="">全部动作</option>
          <option v-for="a in actions" :key="a" :value="a">{{ a }}</option>
        </select>
        <select v-model="filters.ok">
          <option value="">全部结果</option>
          <option value="true">成功</option>
          <option value="false">失败</option>
        </select>
        <input v-model="filters.keyword" type="text" placeholder="搜索 动作/目标/路径/IP" style="min-width: 220px" />
        <span class="muted">共 {{ total }} 条</span>
        <span class="spacer" />
        <button class="btn ghost" :disabled="loading" @click="load()">刷新</button>
        <button class="btn ghost" @click="clearLogs">清理</button>
      </div>

      <div v-if="items.length" class="table-wrap">
        <table class="table">
          <thead>
            <tr>
              <th style="width: 160px">时间</th>
              <th>动作</th>
              <th>目标</th>
              <th style="width: 90px">结果</th>
              <th style="width: 130px">来源 IP</th>
              <th style="width: 80px">耗时</th>
              <th>路径</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="it in items" :key="it.id">
              <td class="muted">{{ fmtTime(it.ts) }}</td>
              <td>{{ it.action }}</td>
              <td class="mono muted" style="max-width: 220px; overflow: hidden; text-overflow: ellipsis">{{ it.target || '-' }}</td>
              <td>
                <span class="badge" :class="it.ok ? 'ok' : 'err'">
                  {{ it.ok ? '成功' : (it.statusCode ? '失败 ' + it.statusCode : '失败') }}
                </span>
              </td>
              <td class="mono muted">{{ it.ip || '-' }}</td>
              <td class="muted">{{ it.durationMs }} ms</td>
              <td class="mono muted" style="max-width: 300px; overflow: hidden; text-overflow: ellipsis">{{ it.path }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="empty">{{ loading ? '加载中...' : '暂无操作日志' }}</div>

      <AppPagination
        v-if="total > PAGE_SIZE"
        :page="page"
        :total-pages="totalPages"
        :total="total"
        @change="(p: number) => (page = p)"
      />
    </div>

    <AppToast :text="toast.text" :ok="toast.ok" />
  </div>
</template>
