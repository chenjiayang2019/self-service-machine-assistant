<template>
  <div>
    <div class="page-head">
      <h1>设备分组</h1>
      <span class="muted">分组只做逻辑归属；删除分组为软删，设备记录永不删除</span>
      <span style="flex: 1"></span>
      <el-button type="primary" @click="openCreate">新建分组</el-button>
      <el-button @click="refreshAll">刷新</el-button>
    </div>

    <div class="group-layout">
      <!-- 左：分组列表 -->
      <el-card shadow="never" class="group-side">
        <el-input v-model="groupKeyword" placeholder="搜索分组" clearable />

        <div class="group-list">
          <div
            v-for="g in filteredGroups"
            :key="g.name"
            class="group-item"
            :class="{ active: g.name === current }"
            @click="current = g.name"
          >
            <div class="group-item-main">
              <span class="group-name" :title="g.name">{{ g.name }}</span>
              <el-tag size="small" :type="g.deviceCount > 0 ? 'primary' : 'info'" effect="plain">
                {{ g.deviceCount }} 台
              </el-tag>
            </div>
            <div v-if="g.note" class="group-note" :title="g.note">{{ g.note }}</div>
            <div class="group-item-actions">
              <el-button link type="primary" size="small" @click.stop="openRename(g)">改名</el-button>
              <el-tooltip :disabled="g.deviceCount === 0" content="组内还有设备，不能删除" placement="top">
                <span>
                  <el-button link type="danger" size="small" :disabled="g.deviceCount > 0" @click.stop="removeGroup(g)">
                    删除
                  </el-button>
                </span>
              </el-tooltip>
            </div>
          </div>

          <div v-if="!filteredGroups.length" class="empty">
            {{ groups.length ? '没有匹配的分组' : '还没有分组' }}
          </div>
        </div>
      </el-card>

      <!-- 右：分组内设备 -->
      <el-card shadow="never" class="group-main">
        <template #header>
          <div class="group-main-head">
            <div class="group-main-title">
              <template v-if="current">
                <strong>{{ current }}</strong>
                <span class="muted">{{ devices.length }} 台设备</span>
              </template>
              <strong v-else class="muted">未选择分组</strong>
            </div>
            <div style="display: flex; gap: 8px; align-items: center;">
              <el-input v-model="deviceKeyword" placeholder="按设备 ID / 名称搜索" clearable style="width: 220px;" />
              <el-button :disabled="!current" @click="openAdd">添加设备</el-button>
            </div>
          </div>
        </template>

        <el-table
          v-if="current"
          :data="devices"
          size="small"
          stripe
          scrollbar-always-on
          empty-text="该分组暂无设备，点右上「添加设备」开始"
        >
          <el-table-column label="名称" min-width="110">
            <template #default="{ row }">
              <el-tag v-if="row.deletedAt" size="small" type="info" effect="plain" style="margin-right: 6px;">已删除</el-tag>
              {{ row.deviceName || row.deviceId }}
            </template>
          </el-table-column>
          <el-table-column prop="deviceId" label="设备 ID" min-width="180" show-overflow-tooltip />
          <el-table-column label="版本" width="75">
            <template #default="{ row }">{{ row.appVersion || '-' }}</template>
          </el-table-column>
          <el-table-column label="状态" width="75">
            <template #default="{ row }">
              <el-tag size="small" :type="row.online ? 'success' : 'info'" effect="plain">
                {{ row.online ? '在线' : '离线' }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column label="所属分组" min-width="120">
            <template #default="{ row }">
              <el-tag
                v-for="gname in row.groups ?? []"
                :key="gname"
                size="small"
                effect="plain"
                style="margin: 2px 4px 2px 0"
              >{{ gname }}</el-tag>
              <span v-if="!(row.groups ?? []).length" class="muted">-</span>
            </template>
          </el-table-column>
          <el-table-column label="最近上报" width="140">
            <template #default="{ row }">
              <span class="muted">{{ fmtTime(row.lastSeen) }}</span>
            </template>
          </el-table-column>
          <el-table-column label="操作" width="140" align="right">
            <template #default="{ row }">
              <el-button link type="primary" size="small" @click="goDetail(row)">详情</el-button>
              <el-popconfirm
                title="移出所有分组？（不删除设备记录）"
                confirm-button-text="移出"
                cancel-button-text="取消"
                @confirm="clearGroups(row)"
              >
                <template #reference>
                  <el-button link type="danger" size="small">清空分组</el-button>
                </template>
              </el-popconfirm>
            </template>
          </el-table-column>
        </el-table>

        <div v-else class="empty">左侧选择或新建一个分组</div>
      </el-card>
    </div>

    <!-- 新建 / 改名 -->
    <el-dialog v-model="dlg.open" :title="dlg.mode === 'create' ? '新建分组' : '重命名分组'" width="440px">
      <el-form label-width="76px" @submit.prevent>
        <el-form-item label="分组名称">
          <el-input
            v-model="dlg.value"
            maxlength="40"
            show-word-limit
            placeholder="如：华北区 / 一号矿井"
            @keyup.enter="submitGroup"
          />
        </el-form-item>
        <el-form-item label="备注">
          <el-input v-model="dlg.note" maxlength="60" placeholder="可选，便于识别分组用途" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="dlg.open = false">取消</el-button>
        <el-button type="primary" :loading="dlg.busy" @click="submitGroup">确定</el-button>
      </template>
    </el-dialog>

    <!-- 添加设备 -->
    <el-dialog v-model="addOpen" :title="`添加设备到「${current}」`" width="600px">
      <el-input v-model="addKeyword" placeholder="按设备 ID 搜索" clearable style="margin-bottom: 10px;" />
      <div class="pick-list">
        <label v-for="d in candidates" :key="d.deviceId" class="pick-row">
          <el-checkbox v-model="addSelected" :value="d.deviceId" />
          <span class="mono">{{ d.deviceId }}</span>
          <span style="flex: 1"></span>
          <el-tag v-for="gname in d.groups ?? []" :key="gname" size="small" effect="plain">{{ gname }}</el-tag>
          <span v-if="!(d.groups ?? []).length" class="muted">未分组</span>
        </label>
        <div v-if="!candidates.length" class="empty">没有匹配的设备</div>
      </div>
      <template #footer>
        <el-button @click="addOpen = false">取消</el-button>
        <el-button type="primary" :loading="addBusy" :disabled="!addSelected.length" @click="confirmAdd">
          加入（{{ addSelected.length }}）
        </el-button>
      </template>
    </el-dialog>
  </div>
</template>

<script setup lang="ts">
import { errText } from '~/composables/useApi'
useHead({ title: '设备分组' })
// 和其他一级页保持一致：keepalive 让「切走再回来」保留当前分组、搜索词与滚动位置，
// 而不是每次回到「默认选中第一个分组」的状态。
definePageMeta({
  keepalive: true,
  help: '分组只做逻辑归属：一台设备可属于多个分组，删除分组为软删、设备记录永不删除。这里改分组等价于设备详情页改分组（会同步主分组）。'
})

const { notify } = useToast()
// 显式取注入了鉴权头的 api 函数：新页面在部分构建下拿不到 $api 的自动导入（曾导致 500）
const api = (useNuxtApp() as any).$api as any

const { data: groupsData, refresh: refreshGroups } = await useFetch<any>('/api/admin/groups', { default: () => null, $fetch: api })
const { data: devicesData, refresh: refreshDevices } = await useFetch<any>('/api/admin/devices', { default: () => null, $fetch: api })

const groups = computed<any[]>(() => groupsData.value?.data?.groups ?? [])
const allDevices = computed<any[]>(() => devicesData.value?.data?.devices ?? [])

const current = ref('')
const groupKeyword = ref('')
const deviceKeyword = ref('')

const filteredGroups = computed(() => {
  const kw = groupKeyword.value.trim().toLowerCase()
  return groups.value.filter(
    (g: any) => !kw || g.name.toLowerCase().includes(kw) || String(g.note || '').toLowerCase().includes(kw)
  )
})

const devices = computed(() => {
  const kw = deviceKeyword.value.trim().toLowerCase()
  return allDevices.value
    .filter((d: any) => (d.groups ?? []).includes(current.value))
    .filter(
      (d: any) => !kw || String(d.deviceId).toLowerCase().includes(kw) || String(d.deviceName || '').toLowerCase().includes(kw)
    )
})

// 进页面默认选中第一个分组，省一次点击；分组被删光时清空选中
watch(groups, (list) => {
  if (list.length && !list.some((g: any) => g.name === current.value)) current.value = list[0].name
  if (!list.length) current.value = ''
}, { immediate: true })

const addOpen = ref(false)
const addBusy = ref(false)
const addKeyword = ref('')
const addSelected = ref<string[]>([])
const addGroups = ref<string[]>([])

const candidates = computed(() => {
  const kw = addKeyword.value.trim().toLowerCase()
  return allDevices.value.filter((d: any) => !kw || String(d.deviceId).toLowerCase().includes(kw))
})

// 新建 / 改名共用一个对话框（替掉 window.prompt）
const dlg = reactive({ open: false, mode: 'create' as 'create' | 'rename', value: '', note: '', busy: false, original: '' })

function fmtTime(v: any) {
  if (!v) return '-'
  return new Date(v).toLocaleString('zh-CN', { hour12: false })
}

async function refreshAll() {
  await Promise.all([refreshGroups(), refreshDevices()])
}

function openCreate() {
  dlg.mode = 'create'
  dlg.value = ''
  dlg.note = ''
  dlg.original = ''
  dlg.open = true
}

function openRename(g: any) {
  dlg.mode = 'rename'
  dlg.value = g.name
  dlg.note = g.note || ''
  dlg.original = g.name
  dlg.open = true
}

async function submitGroup() {
  const name = dlg.value.trim()
  if (!name) { notify('分组名不能为空', false); return }
  dlg.busy = true
  try {
    if (dlg.mode === 'create') {
      await api('/api/admin/groups', { method: 'POST', body: { name, note: dlg.note } })
      notify('分组已创建')
      await refreshAll()
      current.value = name
    } else {
      const r: any = await api(`/api/admin/groups/${encodeURIComponent(dlg.original)}`, {
        method: 'PATCH',
        body: { name, note: dlg.note }
      })
      notify(`已更新，同步调整 ${r?.data?.renamedDevices ?? 0} 台设备的归属`)
      if (current.value === dlg.original) current.value = name
      await refreshAll()
    }
    dlg.open = false
  } catch (e: any) {
    notify(errText(e), false)
  } finally {
    dlg.busy = false
  }
}

async function removeGroup(g: any) {
  if (g.deviceCount > 0) { notify(`分组内还有 ${g.deviceCount} 台设备，请先移出`, false); return }
  try {
    await api(`/api/admin/groups/${encodeURIComponent(g.name)}`, { method: 'DELETE' })
    notify('分组已删除（软删）')
    if (current.value === g.name) current.value = ''
    await refreshAll()
  } catch (e: any) { notify(errText(e), false) }
}

function openAdd() {
  addKeyword.value = ''
  addSelected.value = []
  addGroups.value = current.value ? [current.value] : []
  addOpen.value = true
}

/** 多对多：一台设备可同时属于多个分组（第一个作为"主分组"） */
async function applyGroups(deviceId: string, gs: string[], tip = '') {
  try {
    await api('/api/admin/groups/members', { method: 'POST', body: { deviceId, groups: gs } })
    notify(tip || (gs.length ? `已设置分组：${gs.join('、')}` : '已移出所有分组'))
    await refreshAll()
  } catch (e: any) { notify(errText(e), false) }
}

async function clearGroups(d: any) {
  await applyGroups(d.deviceId, [])
}

async function confirmAdd() {
  if (!addSelected.value.length) return
  addBusy.value = true
  try {
    for (const id of addSelected.value) {
      // 合并目标分组与已有分组（不覆盖其它组的归属）
      const existing = (allDevices.value.find((d: any) => d.deviceId === id)?.groups ?? []) as string[]
      const merged = Array.from(new Set([...existing, ...addGroups.value]))
      await api('/api/admin/groups/members', { method: 'POST', body: { deviceId: id, groups: merged } })
    }
    notify(`已更新 ${addSelected.value.length} 台设备的分组`)
    addOpen.value = false
    await refreshAll()
  } catch (e: any) { notify(errText(e), false) } finally { addBusy.value = false }
}

function goDetail(row: any) {
  navigateTo(`/devices/${row.deviceId}`)
}
</script>

<style scoped>
.page-head { display: flex; align-items: center; gap: 12px; margin-bottom: 16px; }
.page-head h1 { margin: 0; font-size: 20px; white-space: nowrap; flex-shrink: 0; }
.page-head .muted { font-size: 13px; min-width: 0; }

/* 两栏撑满可用高度，各自独立滚动 */
.group-layout {
  display: grid;
  grid-template-columns: 280px minmax(0, 1fr);
  gap: 16px;
  align-items: stretch;
  height: calc(100vh - 150px);
  min-height: 420px;
}
.group-side :deep(.el-card__body) { padding: 10px; overflow: auto; max-height: calc(100vh - 200px); }
.group-main :deep(.el-card__body) { padding: 0; overflow: auto; }

.group-list { margin-top: 8px; }
.group-item {
  position: relative;
  padding: 10px 12px;
  border-radius: 8px;
  cursor: pointer;
  border: 1px solid transparent;
  transition: background .12s ease, border-color .12s ease;
}
.group-item:hover { background: rgba(127, 127, 127, .08); }
.group-item.active { background: rgba(56, 139, 253, .12); border-color: rgba(56, 139, 253, .45); }
.group-item.active::before {
  content: '';
  position: absolute; left: 0; top: 10px; bottom: 10px; width: 3px;
  border-radius: 3px; background: var(--primary, #388bfd);
}
.group-item-main { display: flex; align-items: center; gap: 8px; }
.group-name {
  font-size: 14px; font-weight: 600;
  overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
}
.group-note {
  font-size: 12px; color: var(--muted, #94a3b8); margin-top: 2px;
  overflow: hidden; text-overflow: ellipsis; white-space: nowrap;
}
/* 操作按钮默认隐藏，悬停/选中才显形 */
.group-item-actions { display: flex; gap: 4px; margin-top: 4px; opacity: 0; transition: opacity .12s ease; }
.group-item:hover .group-item-actions,
.group-item.active .group-item-actions { opacity: 1; }

.group-main-head { display: flex; align-items: center; gap: 12px; }
.group-main-title { display: flex; align-items: baseline; gap: 10px; flex: 1; min-width: 0; }

.pick-list { max-height: 46vh; overflow: auto; border: 1px solid var(--border, #e5e7eb); border-radius: 6px; }
.pick-row {
  display: flex; align-items: center; gap: 8px;
  padding: 7px 10px; border-bottom: 1px solid rgba(127, 127, 127, .12); cursor: pointer;
}
.pick-row:hover { background: rgba(127, 127, 127, .06); }
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
</style>