<script setup lang="ts">
import { errText } from '~/composables/useApi'
useHead({ title: '角色权限 - 自助机后台管理系统' })
definePageMeta({
  keepalive: true,
  help: '角色存数据库，可新建/改权限/删除；内置管理员锁定（权限恒为全部、不可改不可删），内置运维/只读可改权限但不可删；仍有账号使用的角色禁止删除。'
})

const { $api } = useNuxtApp()
const { notify } = useToast()

interface RoleView {
  key: string
  label: string
  permissions: string[]
  builtin: boolean
  locked: boolean
  accountCount: number
}

const roles = ref<RoleView[]>([])
const permissions = ref<Record<string, string>>({})
const loading = ref(false)
const permissionEntries = computed(() => Object.entries(permissions.value))
const permissionCount = computed(() => permissionEntries.value.length)

async function load() {
  loading.value = true
  try {
    const r: any = await $api('/api/admin/roles')
    roles.value = r?.data?.roles ?? []
    permissions.value = r?.data?.permissions ?? {}
  } catch (e: any) {
    notify(errText(e, '加载角色权限失败'), false)
  } finally {
    loading.value = false
  }
}
await load()
let activatedOnce = false
onActivated(() => {
  if (activatedOnce) load()
  activatedOnce = true
})

// ---------- 查看（只读）----------
const viewOpen = ref(false)
const viewing = reactive<{ key: string, label: string, permissions: string[], accountCount: number }>({
  key: '', label: '', permissions: [], accountCount: 0
})

function openView(row: RoleView) {
  viewing.key = row.key
  viewing.label = row.label
  viewing.permissions = [...row.permissions]
  viewing.accountCount = row.accountCount
  viewOpen.value = true
}

// ---------- 新建角色 ----------
const createOpen = ref(false)
const createBusy = ref(false)
const createForm = reactive<{ label: string, permissions: string[] }>({ label: '', permissions: ['view'] })

function openCreate() {
  createForm.label = ''
  createForm.permissions = ['view']
  createOpen.value = true
}

async function doCreate() {
  if (!createForm.label.trim()) {
    notify('请填写角色名称', false)
    return
  }
  createBusy.value = true
  try {
    const r: any = await $api('/api/admin/roles', {
      method: 'POST',
      body: { label: createForm.label.trim(), permissions: createForm.permissions }
    })
    if (r.code !== 0) throw new Error(r.message || '创建失败')
    notify(`角色「${r.data?.role?.label ?? createForm.label}」已创建`)
    createOpen.value = false
    await load()
  } catch (e: any) {
    notify(errText(e, '创建失败'), false)
  } finally {
    createBusy.value = false
  }
}

// ---------- 编辑权限 / 名称 ----------
const editOpen = ref(false)
const editBusy = ref(false)
const editing = reactive<{ key: string, label: string, permissions: string[], builtin: boolean }>({
  key: '', label: '', permissions: [], builtin: false
})

function openEdit(row: RoleView) {
  if (row.locked) return
  editing.key = row.key
  editing.label = row.label
  editing.permissions = [...row.permissions]
  editing.builtin = row.builtin
  editOpen.value = true
}

async function doSave() {
  if (!editing.builtin && !editing.label.trim()) {
    notify('请填写角色名称', false)
    return
  }
  editBusy.value = true
  try {
    const body: any = { permissions: editing.permissions }
    if (!editing.builtin) body.label = editing.label.trim()
    const r: any = await $api(`/api/admin/roles/${encodeURIComponent(editing.key)}`, { method: 'PATCH', body })
    if (r.code !== 0) throw new Error(r.message || '保存失败')
    notify(`角色「${r.data?.role?.label ?? editing.label}」已更新`)
    editOpen.value = false
    await load()
  } catch (e: any) {
    notify(errText(e, '保存失败'), false)
  } finally {
    editBusy.value = false
  }
}

// ---------- 删除 ----------
const { confirm } = useConfirm()

async function remove(row: RoleView) {
  if (row.builtin || row.locked) return
  if (row.accountCount > 0) {
    notify(`还有 ${row.accountCount} 个账号在使用该角色，请先调整这些账号`, false)
    return
  }
  const ok = await confirm(`确定删除角色「${row.label}」？此操作不可恢复。`, '删除角色')
  if (!ok) return
  try {
    const r: any = await $api(`/api/admin/roles/${encodeURIComponent(row.key)}`, { method: 'DELETE' })
    if (r.code !== 0) throw new Error(r.message || '删除失败')
    notify(`角色「${row.label}」已删除`)
    await load()
  } catch (e: any) {
    notify(errText(e, '删除失败'), false)
  }
}
</script>

<template>
  <div>
    <div class="page-head">
      <h1>角色权限</h1>
      <span class="muted">管理员锁定；内置与占用中的角色不可删</span>
      <span style="flex: 1"></span>
      <el-button @click="navigateTo('/accounts')">去「账号管理」</el-button>
      <el-button type="primary" @click="openCreate">+ 新建角色</el-button>
    </div>

    <el-card shadow="never">
      <template #header>
        <div class="card-head"><span>角色</span><span class="muted">共 {{ roles.length }} 个</span></div>
      </template>
      <el-table :data="roles" size="small" stripe scrollbar-always-on v-loading="loading" empty-text="没有角色（内置角色会在服务启动时自动补齐）">
        <el-table-column label="角色名称" min-width="170">
          <template #default="{ row }">
            <span class="role-name">{{ row.label }}</span>
            <el-tag v-if="row.locked" size="small" type="warning" effect="plain" class="tag">已锁定</el-tag>
            <el-tag v-else-if="row.builtin" size="small" type="info" effect="plain" class="tag">内置</el-tag>
            <el-tag v-else size="small" type="success" effect="plain" class="tag">自定义</el-tag>
          </template>
        </el-table-column>
        <el-table-column label="标识" width="140">
          <template #default="{ row }"><span class="mono muted">{{ row.key }}</span></template>
        </el-table-column>
        <el-table-column label="权限点" width="90" align="center">
          <template #default="{ row }">{{ row.permissions.length }} / {{ permissionCount }}</template>
        </el-table-column>
        <el-table-column label="账号" width="70" align="center">
          <template #default="{ row }">{{ row.accountCount }}</template>
        </el-table-column>
        <el-table-column label="操作" width="190" fixed="right">
          <template #default="{ row }">
            <el-button link type="primary" size="small" @click="openView(row)">查看</el-button>
            <el-button v-if="!row.locked" link type="primary" size="small" @click="openEdit(row)">编辑</el-button>
            <el-button
              v-if="!row.builtin"
              link
              type="danger"
              size="small"
              :disabled="row.accountCount > 0"
              :title="row.accountCount > 0 ? `仍有 ${row.accountCount} 个账号使用该角色` : '删除角色'"
              @click="remove(row)"
            >删除</el-button>
          </template>
        </el-table-column>
      </el-table>
      <p class="muted note">
        内置管理员角色锁定：权限恒为全部权限点，不可修改、不可删除；内置运维 / 只读可调整权限但不可删除。
      </p>
    </el-card>

    <!-- 查看角色（只读） -->
    <el-dialog v-model="viewOpen" :title="`查看角色 · ${viewing.label}`" width="520px">
      <el-form label-width="90px">
        <el-form-item label="角色名称"><span>{{ viewing.label }}</span></el-form-item>
        <el-form-item label="标识"><span class="mono">{{ viewing.key }}</span></el-form-item>
        <el-form-item label="账号数"><span>{{ viewing.accountCount }} 个</span></el-form-item>
        <el-form-item label="权限点">
          <el-checkbox-group :model-value="viewing.permissions" class="perm-grid">
            <el-checkbox v-for="[key, desc] in permissionEntries" :key="key" :value="key" disabled>
              <span class="mono">{{ key }}</span>
              <span class="perm-desc">{{ desc }}</span>
            </el-checkbox>
          </el-checkbox-group>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="viewOpen = false">关闭</el-button>
      </template>
    </el-dialog>

    <!-- 新建角色 -->
    <el-dialog v-model="createOpen" title="新建角色" width="520px">
      <el-form label-width="90px">
        <el-form-item label="角色名称" required>
          <el-input v-model="createForm.label" maxlength="24" show-word-limit placeholder="如：值班员 / 审核员" />
        </el-form-item>
        <el-form-item label="权限点">
          <el-checkbox-group v-model="createForm.permissions" class="perm-grid">
            <el-checkbox v-for="[key, desc] in permissionEntries" :key="key" :value="key" :disabled="key === 'view'">
              <span class="mono">{{ key }}</span>
              <span class="perm-desc">{{ desc }}</span>
            </el-checkbox>
          </el-checkbox-group>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="createOpen = false">取消</el-button>
        <el-button type="primary" :loading="createBusy" @click="doCreate">创建</el-button>
      </template>
    </el-dialog>

    <!-- 编辑角色 -->
    <el-dialog v-model="editOpen" :title="`编辑角色 · ${editing.label}`" width="520px">
      <el-form label-width="90px">
        <el-form-item label="角色名称">
          <el-input v-model="editing.label" maxlength="24" show-word-limit :disabled="editing.builtin" />
        </el-form-item>
        <el-form-item label="权限点">
          <el-checkbox-group v-model="editing.permissions" class="perm-grid">
            <el-checkbox
              v-for="[key, desc] in permissionEntries"
              :key="key"
              :value="key"
              :disabled="key === 'view'"
            >
              <span class="mono">{{ key }}</span>
              <span class="perm-desc">{{ desc }}</span>
            </el-checkbox>
          </el-checkbox-group>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="editOpen = false">取消</el-button>
        <el-button type="primary" :loading="editBusy" @click="doSave">保存</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.page-head { display: flex; align-items: center; gap: 12px; margin-bottom: 16px; }
.page-head h1 { margin: 0; font-size: 20px; white-space: nowrap; flex-shrink: 0; }
.page-head .muted { font-size: 13px; min-width: 0; }
.card-head { display: flex; align-items: center; gap: 10px; }
.card-head .muted { font-size: 12.5px; color: var(--muted, #94a3b8); }
.role-name { font-weight: 500; }
.tag { margin-left: 8px; }
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
.note { margin: 10px 0 0; font-size: 12px; }
.perm-grid { display: grid; grid-template-columns: 1fr; gap: 2px 0; }
.perm-desc { margin-left: 6px; color: var(--muted, #94a3b8); font-size: 12.5px; }
</style>
