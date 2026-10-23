<script setup lang="ts">
import { errText } from '~/composables/useApi'
useHead({ title: '账号角色 - 自助机后台管理系统' })
definePageMeta({
  keepalive: true,
  help: '账号与角色管理（仅管理员可见）。管理员密钥是超级入口（break-glass）；日常使用请为每个人创建降权账号。停用账号会立即作废其全部会话。'
})

const { $api } = useNuxtApp()
const { notify } = useToast()

interface AccountRow {
  id: number
  username: string
  role: string
  enabled: number
  note: string
  created_at: string
  last_login_at: string | null
}

const accounts = ref<AccountRow[]>([])
const catalog = ref<{
  permissions: Record<string, string>
  roles: Record<string, { label: string; permissions: string[] }>
}>({ permissions: {}, roles: {} })
const loading = ref(false)

const ROLE_TAGS: Record<string, { label: string, type: string }> = {
  admin: { label: '管理员', type: 'danger' },
  editor: { label: '运维', type: 'warning' },
  readonly: { label: '只读', type: 'info' }
}

async function load() {
  loading.value = true
  try {
    const [a, c]: any[] = await Promise.all([
      $api('/api/admin/accounts'),
      $api('/api/admin/accounts/roles')
    ])
    accounts.value = a?.data?.accounts ?? []
    catalog.value = c?.data ?? { permissions: {}, roles: {} }
  } catch (e: any) {
    notify(errText(e, '加载账号失败'), false)
  } finally {
    loading.value = false
  }
}
await load()

// ---------- 新建账号 ----------
const createOpen = ref(false)
const createForm = reactive({ username: '', password: '', role: 'editor', note: '' })
const createBusy = ref(false)

function openCreate() {
  createForm.username = ''
  createForm.password = ''
  createForm.role = 'editor'
  createForm.note = ''
  createOpen.value = true
}

async function doCreate() {
  createBusy.value = true
  try {
    const r: any = await $api('/api/admin/accounts', {
      method: 'POST',
      body: { ...createForm }
    })
    if (r.code !== 0) throw new Error(r.message || '创建失败')
    notify(`账号 ${createForm.username} 已创建`)
    createOpen.value = false
    await load()
  } catch (e: any) {
    notify(errText(e, '创建失败'), false)
  } finally {
    createBusy.value = false
  }
}

// ---------- 重置密码 ----------
const pwOpen = ref(false)
const pwForm = reactive({ id: 0, username: '', password: '' })
const pwBusy = ref(false)

function openReset(row: AccountRow) {
  pwForm.id = row.id
  pwForm.username = row.username
  pwForm.password = ''
  pwOpen.value = true
}

async function doReset() {
  pwBusy.value = true
  try {
    const r: any = await $api(`/api/admin/accounts/${pwForm.id}`, {
      method: 'PATCH',
      body: { action: 'reset-password', password: pwForm.password }
    })
    if (r.code !== 0) throw new Error(r.message || '重置失败')
    notify(`账号 ${pwForm.username} 的密码已重置`)
    pwOpen.value = false
  } catch (e: any) {
    notify(errText(e, '重置失败'), false)
  } finally {
    pwBusy.value = false
  }
}

// ---------- 停用 / 启用 / 删除 / 改角色 ----------
async function setEnabled(row: AccountRow, enabled: boolean) {
  try {
    const r: any = await $api(`/api/admin/accounts/${row.id}`, {
      method: 'PATCH',
      body: { action: enabled ? 'enable' : 'disable' }
    })
    if (r.code !== 0) throw new Error(r.message || '操作失败')
    notify(enabled ? `账号 ${row.username} 已启用` : `账号 ${row.username} 已停用（会话全部作废）`)
    await load()
  } catch (e: any) {
    notify(errText(e, '操作失败'), false)
  }
}

async function setRole(row: AccountRow, role: string) {
  try {
    const r: any = await $api(`/api/admin/accounts/${row.id}`, {
      method: 'PATCH',
      body: { action: 'set-role', role }
    })
    if (r.code !== 0) throw new Error(r.message || '操作失败')
    notify(`账号 ${row.username} 角色已调整为 ${ROLE_TAGS[role]?.label ?? role}`)
    await load()
  } catch (e: any) {
    notify(errText(e, '操作失败'), false)
  }
}

const { confirm } = useConfirm()
async function remove(row: AccountRow) {
  const ok = await confirm(`确定删除账号 ${row.username}？其全部会话将作废，此操作不可恢复。`, '删除账号')
  if (!ok) return
  try {
    const r: any = await $api(`/api/admin/accounts/${row.id}`, { method: 'DELETE' })
    if (r.code !== 0) throw new Error(r.message || '删除失败')
    notify(`账号 ${row.username} 已删除`)
    await load()
  } catch (e: any) {
    notify(errText(e, '删除失败'), false)
  }
}

const fmtTime = (iso?: string) => (iso ? new Date(iso).toLocaleString() : '-')
</script>

<template>
  <div>
    <div class="page-head">
      <h1>账号角色</h1>
      <span class="muted">管理员密钥是超级入口（break-glass）；日常使用请为每个人创建降权账号，操作日志可归因到人</span>
      <span style="flex: 1"></span>
      <el-button type="primary" @click="openCreate">+ 新建账号</el-button>
    </div>

    <el-card shadow="never" class="mb">
      <template #header>
        <div class="card-head"><span>账号</span><span class="muted">共 {{ accounts.length }} 个</span></div>
      </template>
      <el-table :data="accounts" size="small" stripe scrollbar-always-on v-loading="loading" empty-text="还没有账号——点右上角「新建账号」创建第一个">
        <el-table-column label="用户名" min-width="140">
          <template #default="{ row }"><span class="mono">{{ row.username }}</span></template>
        </el-table-column>
        <el-table-column label="角色" width="110">
          <template #default="{ row }">
            <el-select :model-value="row.role" size="small" style="width: 90px;" @change="(v: string) => setRole(row, v)">
              <el-option v-for="(info, key) in catalog.roles" :key="key" :value="key" :label="info.label" />
            </el-select>
          </template>
        </el-table-column>
        <el-table-column label="状态" width="90">
          <template #default="{ row }">
            <el-tag size="small" :type="row.enabled ? 'success' : 'info'" effect="plain">{{ row.enabled ? '启用' : '停用' }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column label="备注" min-width="140" show-overflow-tooltip>
          <template #default="{ row }"><span class="muted">{{ row.note || '-' }}</span></template>
        </el-table-column>
        <el-table-column label="最近登录" width="160">
          <template #default="{ row }"><span class="muted">{{ fmtTime(row.last_login_at) }}</span></template>
        </el-table-column>
        <el-table-column label="创建时间" width="160">
          <template #default="{ row }"><span class="muted">{{ fmtTime(row.created_at) }}</span></template>
        </el-table-column>
        <el-table-column label="操作" width="210" fixed="right">
          <template #default="{ row }">
            <el-button link type="primary" size="small" @click="openReset(row)">重置密码</el-button>
            <el-button link :type="row.enabled ? 'warning' : 'success'" size="small" @click="setEnabled(row, !row.enabled)">
              {{ row.enabled ? '停用' : '启用' }}
            </el-button>
            <el-button link type="danger" size="small" @click="remove(row)">删除</el-button>
          </template>
        </el-table-column>
      </el-table>
    </el-card>

    <el-card shadow="never">
      <template #header>
        <div class="card-head">
          <span>角色与权限</span>
          <span class="muted">固定三角色；权限点随代码定义（见 server/utils/roles.ts），不做运行时自定义</span>
        </div>
      </template>
      <el-table :data="Object.entries(catalog.permissions)" size="small" stripe scrollbar-always-on>
        <el-table-column label="权限点" width="170">
          <template #default="{ row }"><span class="mono">{{ row[0] }}</span></template>
        </el-table-column>
        <el-table-column label="说明" min-width="240">
          <template #default="{ row }">{{ row[1] }}</template>
        </el-table-column>
        <el-table-column v-for="(info, key) in catalog.roles" :key="key" :label="info.label" width="100" align="center">
          <template #default="{ row }">
            <span v-if="info.permissions.includes(row[0])" class="has-perm">✓</span>
            <span v-else class="muted">—</span>
          </template>
        </el-table-column>
      </el-table>
      <p class="muted" style="margin: 10px 0 0; font-size: 12px;">
        未登记前缀的写接口按 fail-closed 处理：仅管理员可调用（会在操作日志里以 403 暴露，提醒补映射）。
      </p>
    </el-card>

    <!-- 新建账号 -->
    <el-dialog v-model="createOpen" title="新建账号" width="420px">
      <el-form label-width="90px">
        <el-form-item label="用户名" required>
          <el-input v-model="createForm.username" placeholder="2~32 位字母/数字/._-" />
        </el-form-item>
        <el-form-item label="初始密码" required>
          <el-input v-model="createForm.password" type="password" show-password placeholder="至少 8 位" />
        </el-form-item>
        <el-form-item label="角色" required>
          <el-select v-model="createForm.role" style="width: 100%;">
            <el-option v-for="(info, key) in catalog.roles" :key="key" :value="key" :label="info.label" />
          </el-select>
        </el-form-item>
        <el-form-item label="备注">
          <el-input v-model="createForm.note" placeholder="给谁用的（可选）" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="createOpen = false">取消</el-button>
        <el-button type="primary" :loading="createBusy" @click="doCreate">创建</el-button>
      </template>
    </el-dialog>

    <!-- 重置密码 -->
    <el-dialog v-model="pwOpen" :title="`重置密码 · ${pwForm.username}`" width="420px">
      <el-form label-width="90px">
        <el-form-item label="新密码" required>
          <el-input v-model="pwForm.password" type="password" show-password placeholder="至少 8 位" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="pwOpen = false">取消</el-button>
        <el-button type="primary" :loading="pwBusy" @click="doReset">确认重置</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.page-head { display: flex; align-items: center; gap: 12px; margin-bottom: 16px; }
.page-head h1 { margin: 0; font-size: 20px; }
.page-head .muted { font-size: 13px; }
.card-head { display: flex; align-items: center; gap: 10px; }
.card-head .muted { font-size: 12.5px; color: var(--muted, #94a3b8); }
.mb { margin-bottom: 16px; }
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
.has-perm { color: var(--el-color-success, #67c23a); font-weight: 500; }
</style>
