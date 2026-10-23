<script setup lang="ts">
import { errText } from '~/composables/useApi'
definePageMeta({ keepalive: true, help: '记录后台管理系统上的「所有写操作」（下发配置 / 发布升级 / 下发命令 / 修改设备分组等）与鉴权失败事件，用于事后追溯。请求体不落库，仅记录动作、目标、结果、来源 IP 与耗时。' })
useHead({ title: '操作日志 - 自助机后台管理系统' })

const { $api } = useNuxtApp()
const { notify } = useToast()

const PAGE_SIZE = 20

const filters = reactive({ action: '', ok: '', keyword: '' })
const page = ref(1)
const items = ref<any[]>([])
const total = ref(0)
const actions = ref<string[]>([])
const loading = ref(false)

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
    notify(errText(err, '加载失败'), false)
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

// ---------- 清理（el-dialog 替代 prompt+confirm） ----------
const clearOpen = ref(false)
const clearDays = ref<number>(90)

function openClear() {
  clearDays.value = 90
  clearOpen.value = true
}

async function doClear() {
  const days = Number(clearDays.value ?? 0)
  if (Number.isNaN(days) || days < 0) { notify('请输入非负整数天数', false); return }
  try {
    const res = await $api<any>('/api/admin/oplog/clear', { method: 'POST', body: { beforeDays: days } })
    if (res.code === 0) {
      notify(`已清理 ${res.data.deleted} 条操作日志`)
      clearOpen.value = false
      page.value = 1
      await load()
    } else {
      notify(res.message || '清理失败', false)
    }
  } catch (err: any) {
    notify(errText(err, '清理失败'), false)
  }
}
</script>

<template>
  <div>
    <el-card shadow="never">
      <template #header>
        <div class="card-head">
          <span>操作日志</span>
          <span class="muted">共 {{ total }} 条</span>
          <span style="flex: 1"></span>
          <el-button size="small" :loading="loading" @click="load()">刷新</el-button>
          <el-button size="small" type="danger" plain @click="openClear">清理</el-button>
        </div>
      </template>

      <div class="toolbar">
        <el-select v-model="filters.action" placeholder="全部动作" clearable style="width: 200px;">
          <el-option v-for="a in actions" :key="a" :value="a" :label="a" />
        </el-select>
        <el-select v-model="filters.ok" placeholder="全部结果" clearable style="width: 130px;">
          <el-option value="true" label="成功" />
          <el-option value="false" label="失败" />
        </el-select>
        <el-input v-model="filters.keyword" placeholder="搜索 动作/目标/路径/IP" clearable style="width: 260px;" />
      </div>

      <el-table :data="items" size="small" stripe v-loading="loading" scrollbar-always-on empty-text="暂无操作日志">
        <el-table-column label="时间" width="170">
          <template #default="{ row }"><span class="muted">{{ fmtTime(row.ts) }}</span></template>
        </el-table-column>
        <el-table-column label="操作者" width="120" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono muted">{{ row.actor || '-' }}</span></template>
        </el-table-column>
        <el-table-column prop="action" label="动作" min-width="150" show-overflow-tooltip />
        <el-table-column label="目标" min-width="200" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono muted">{{ row.target || '-' }}</span></template>
        </el-table-column>
        <el-table-column label="结果" width="100">
          <template #default="{ row }">
            <el-tag size="small" effect="plain" :type="row.ok ? 'success' : 'danger'">
              {{ row.ok ? '成功' : (row.statusCode ? '失败 ' + row.statusCode : '失败') }}
            </el-tag>
          </template>
        </el-table-column>
        <el-table-column label="来源 IP" width="140">
          <template #default="{ row }"><span class="mono muted">{{ row.ip || '-' }}</span></template>
        </el-table-column>
        <el-table-column label="耗时" width="90">
          <template #default="{ row }"><span class="muted">{{ row.durationMs }} ms</span></template>
        </el-table-column>
        <el-table-column label="路径" min-width="240" show-overflow-tooltip>
          <template #default="{ row }"><span class="mono muted">{{ row.path }}</span></template>
        </el-table-column>
      </el-table>

      <div class="pager">
        <el-pagination
          v-model:current-page="page"
          :page-size="PAGE_SIZE"
          :total="total"
          layout="total, prev, pager, next, jumper"
          background
          hide-on-single-page
        />
      </div>
    </el-card>

    <el-dialog v-model="clearOpen" title="清理操作日志" width="420px">
      <div class="muted" style="margin-bottom: 12px;">此操作不可恢复。</div>
      <el-form label-width="110px">
        <el-form-item label="清理范围">
          <el-input-number v-model="clearDays" :min="0" :max="3650" />
          <span class="muted" style="margin-left: 8px; font-size: 12px;">天前的日志（0 = 清空全部）</span>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="clearOpen = false">取消</el-button>
        <el-button type="danger" @click="doClear">确认清理</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.card-head { display: flex; align-items: center; gap: 10px; }
.card-head .muted { font-size: 12.5px; color: var(--muted, #94a3b8); }
.toolbar { display: flex; gap: 10px; margin-bottom: 12px; flex-wrap: wrap; }
.pager { display: flex; justify-content: flex-end; margin-top: 12px; }
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
</style>