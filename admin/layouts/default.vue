<template>
  <el-container class="shell">
    <el-aside width="208px" class="sidebar">
      <div class="brand">
        <span class="brand-logo">自</span>
        <span class="brand-text">自助机后台</span>
      </div>
      <el-menu
        :default-active="route.path"
        router
        class="side-menu"
        background-color="transparent"
        text-color="#cbd5e1"
        active-text-color="#ffffff"
      >
        <el-menu-item index="/">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
            <rect x="3" y="3" width="7" height="7" rx="1.5" /><rect x="14" y="3" width="7" height="7" rx="1.5" />
            <rect x="3" y="14" width="7" height="7" rx="1.5" /><rect x="14" y="14" width="7" height="7" rx="1.5" />
          </svg>
          <span>概览</span>
        </el-menu-item>

        <el-menu-item-group title="设备管理">
          <el-menu-item index="/devices">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <rect x="2.5" y="4" width="19" height="13" rx="2" /><path d="M8 20h8M12 17v3" />
            </svg>
            <span>设备台账</span>
          </el-menu-item>
          <el-menu-item index="/groups">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <path d="M4 7a2 2 0 0 1 2-2h3l2 2h7a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z" /><path d="M4 11h16" />
            </svg>
            <span>设备分组</span>
          </el-menu-item>
        </el-menu-item-group>

        <el-menu-item-group title="发布中心">
          <el-menu-item index="/upgrade">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <path d="M12 15V3M7.5 7.5 12 3l4.5 4.5" /><path d="M4 15v3a3 3 0 0 0 3 3h10a3 3 0 0 0 3-3v-3" />
            </svg>
            <span>程序管理</span>
          </el-menu-item>
          <el-menu-item index="/nginx">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <rect x="3" y="4" width="18" height="6" rx="2" /><rect x="3" y="14" width="18" height="6" rx="2" />
              <path d="M7 7h.01M7 17h.01" />
            </svg>
            <span>前端管理</span>
          </el-menu-item>
          <el-menu-item index="/system">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <path d="M12 3v3M12 18v3M3 12h3M18 12h3M5.6 5.6l2.1 2.1M16.3 16.3l2.1 2.1M18.4 5.6l-2.1 2.1M7.7 16.3l-2.1 2.1" />
              <circle cx="12" cy="12" r="3.2" />
            </svg>
            <span>系统管理</span>
          </el-menu-item>
        </el-menu-item-group>

        <el-menu-item-group title="配置与日志">
          <el-menu-item index="/config">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <path d="M4 6h16M4 12h16M4 18h16" /><circle cx="9" cy="6" r="2" /><circle cx="15" cy="12" r="2" /><circle cx="8" cy="18" r="2" />
            </svg>
            <span>终端配置</span>
          </el-menu-item>
          <el-menu-item index="/oplog">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <path d="M5 4h11l3 3v13a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V5a1 1 0 0 1 1-1z" /><path d="M8 10h8M8 14h8M8 18h5" />
            </svg>
            <span>操作日志</span>
          </el-menu-item>
          <el-menu-item index="/logs">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <rect x="4" y="4" width="16" height="16" rx="2" /><path d="M8 9h8M8 13h8M8 17h5" />
            </svg>
            <span>运行日志</span>
          </el-menu-item>
        </el-menu-item-group>

        <el-menu-item-group v-if="role === 'admin'" title="平台设置">
          <el-menu-item index="/setup">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <path d="M9 4h9a2 2 0 0 1 2 2v13a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V8" />
              <path d="M8 2v6M5 2h6" /><path d="M9 12h6M9 16h4" />
            </svg>
            <span>初始化指引</span>
          </el-menu-item>
          <el-menu-item index="/accounts">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <circle cx="9" cy="8" r="3.2" /><path d="M3.5 19c.6-3 2.8-4.5 5.5-4.5S13.9 16 14.5 19" />
              <circle cx="16.5" cy="9.5" r="2.6" /><path d="M15.5 14.7c2.4.2 4.2 1.6 4.8 4.1" />
            </svg>
            <span>账号管理</span>
          </el-menu-item>
          <el-menu-item index="/roles">
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
              <path d="M12 3l7 3v5c0 4.6-3 8.2-7 10-4-1.8-7-5.4-7-10V6z" /><path d="M9.3 11.8l1.9 1.9 3.6-3.8" />
            </svg>
            <span>角色权限</span>
          </el-menu-item>
        </el-menu-item-group>
      </el-menu>
      <div class="sidebar-foot">控制中心 · Admin</div>
    </el-aside>

    <el-container>
      <el-header class="topbar" height="56px">
        <div class="topbar-left">
          <h1 class="topbar-title">
            {{ pageTitle }}
            <span v-if="helpText" class="title-help" tabindex="0" role="note" aria-label="页面说明">
              ?
              <span class="title-help-pop">{{ helpText }}</span>
            </span>
          </h1>
          <div class="breadcrumb">首页<span v-if="pageTitle !== '概览'"> / {{ pageTitle }}</span></div>
        </div>
        <div class="topbar-right">
          <span class="user-chip" :title="identityTitle"><span class="dot" />{{ chipText }}</span>
          <button class="logout" @click="onLogout">退出登录</button>
        </div>
      </el-header>
      <!-- 首次初始化引导：还没有任何账号时提醒创建（master-key 登录的超级入口不受影响） -->
      <el-alert
        v-if="needsBootstrap"
        type="warning"
        :closable="false"
        show-icon
        style="margin: 0 16px;"
      >
        <template #title>
          系统尚未创建任何账号——目前只能用管理员密钥登录。建议先
          <router-link to="/accounts" style="font-weight: 500;">前往「账号管理」</router-link>
          为日常使用创建降权账号，密钥仅留作应急入口。完整步骤与逐项状态见
          <router-link to="/setup" style="font-weight: 500;">初始化指引</router-link>。
        </template>
      </el-alert>
      <!-- 多页签：访问过的菜单保留为标签，可来回切换；配合各页 definePageMeta({keepalive:true}) 保留页面状态 -->
      <div v-if="tabs.length" class="tabbar">
        <button
          v-for="t in tabs"
          :key="t.path"
          class="tabbar-item"
          :class="{ active: isActiveTab(t) }"
          :title="t.title"
          @click="goTab(t)"
        >
          <span class="tabbar-text">{{ t.title }}</span>
          <span v-if="tabs.length > 1" class="tabbar-close" @click.stop="closeTab(t, $event)">×</span>
        </button>
      </div>
      <el-main class="content">
        <div class="container">
          <slot />
        </div>
      </el-main>
    </el-container>
  </el-container>
</template>

<style scoped>
.shell { height: 100vh; }

/* ---------- 侧边栏（深色 workbench 风，配色沿用既有变量） ---------- */
.sidebar {
  background: var(--sidebar, #0f172a);
  display: flex;
  flex-direction: column;
  border-right: 1px solid rgba(255, 255, 255, 0.06);
}
.brand {
  display: flex; align-items: center; gap: 10px;
  padding: 14px 16px;
}
.brand-logo {
  width: 30px; height: 30px; border-radius: 8px;
  background: var(--primary, #388bfd); color: #fff;
  display: inline-flex; align-items: center; justify-content: center;
  font-weight: 700; font-size: 15px;
}
.brand-text { color: #e2e8f0; font-weight: 600; font-size: 14px; }

.side-menu {
  border-right: none; flex: 1;
  overflow-y: auto;
  /* 侧栏只超出几十像素（小高度屏），隐藏经典滚动条；scrollbar-color 在 Chromium 下生效后无需 ::-webkit-* */
  scrollbar-width: thin;
  scrollbar-color: rgba(148, 163, 184, 0.4) transparent;
}
.side-menu :deep(.el-menu-item-group__title) {
  padding: 10px 16px 3px 18px;
  font-size: 11.5px;
  line-height: 1.4;
  letter-spacing: 0.06em;
  color: #7d8ba1;
}
.side-menu :deep(.el-menu-item) {
  height: 40px; line-height: 40px;
  margin: 1.5px 8px; border-radius: 6px;
  font-size: 13.5px;
}
.side-menu :deep(.el-menu-item svg) { width: 16px; height: 16px; margin-right: 8px; }
.side-menu :deep(.el-menu-item:hover) { background: rgba(255, 255, 255, 0.07); }
.side-menu :deep(.el-menu-item.is-active) {
  background: var(--primary, #388bfd);
  font-weight: 600;
}
.sidebar-foot {
  padding: 12px 16px;
  color: #64748b; font-size: 12px;
  border-top: 1px solid rgba(255, 255, 255, 0.06);
}

/* ---------- 主区 ---------- */
.content { padding: 0; background: var(--bg, #f5f7fa); overflow: auto; }

/* ---------- 页签条：与 topbar 同底色形成连续白色头部区 ---------- */
.tabbar {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 9px 20px;
  background: var(--card);
  border-bottom: 1px solid var(--border);
  overflow-x: auto;
  scrollbar-width: thin;
}
.tabbar::-webkit-scrollbar { height: 5px; }
.tabbar::-webkit-scrollbar-thumb { background: #cbd5e1; border-radius: 3px; }
.tabbar::-webkit-scrollbar-track { background: transparent; }

.tabbar-item {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  height: 28px;
  padding: 0 10px;
  border: 1px solid var(--border);
  border-radius: 6px;
  background: var(--card);
  color: var(--text-2);
  font-size: 12.5px;
  line-height: 1;
  cursor: pointer;
  white-space: nowrap;
  transition: color 0.15s ease, border-color 0.15s ease, background 0.15s ease, box-shadow 0.15s ease;
}
.tabbar-item:hover {
  color: var(--primary);
  border-color: #bfdbfe;
  background: #f8fafc;
}
.tabbar-item:focus-visible {
  outline: 2px solid var(--primary);
  outline-offset: 1px;
}
.tabbar-item.active {
  color: #fff;
  background: var(--primary);
  border-color: var(--primary);
  font-weight: 600;
  box-shadow: 0 1px 3px rgba(37, 99, 235, 0.28);
}
.tabbar-item.active:hover {
  background: var(--primary-dark);
  border-color: var(--primary-dark);
  color: #fff;
}
.tabbar-dot {
  width: 5px;
  height: 5px;
  border-radius: 50%;
  background: #cbd5e1;
  flex: 0 0 auto;
  transition: background 0.15s ease;
}
.tabbar-item:hover .tabbar-dot { background: var(--primary); }
.tabbar-item.active .tabbar-dot { background: #fff; }
.tabbar-text {
  max-width: 168px;
  overflow: hidden;
  text-overflow: ellipsis;
  /* 必须单行：设备详情这类带 ID 的长标题否则会折成两行把页签栏撑高 */
  white-space: nowrap;
}
.tabbar-close {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 15px;
  height: 15px;
  margin-left: 1px;
  border-radius: 50%;
  font-size: 12px;
  line-height: 1;
  color: inherit;
  opacity: 0.55;
  transition: background 0.15s ease, opacity 0.15s ease;
}
.tabbar-close:hover {
  opacity: 1;
  background: rgba(30, 41, 59, 0.22);
}

/* 标题后的「?」帮助气泡 */
.title-help {
  position: relative;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 16px;
  height: 16px;
  margin-left: 8px;
  border-radius: 50%;
  border: 1px solid var(--border);
  background: var(--bg);
  color: var(--text-2);
  font-size: 11px;
  font-weight: 700;
  line-height: 1;
  cursor: help;
  vertical-align: middle;
  transition: color 0.15s ease, border-color 0.15s ease;
}
.title-help:hover,
.title-help:focus-visible {
  color: var(--primary);
  border-color: var(--primary);
  outline: none;
}
.title-help-pop {
  position: absolute;
  top: calc(100% + 8px);
  left: -8px;
  z-index: 60;
  width: 380px;
  padding: 10px 12px;
  border-radius: 8px;
  border: 1px solid var(--border);
  background: var(--card);
  color: var(--text);
  font-size: 12.5px;
  font-weight: 400;
  line-height: 1.7;
  text-align: left;
  white-space: normal;
  box-shadow: 0 8px 24px rgba(15, 23, 42, 0.14);
  opacity: 0;
  visibility: hidden;
  transform: translateY(-4px);
  transition: opacity 0.15s ease, transform 0.15s ease, visibility 0.15s;
}
.title-help:hover .title-help-pop,
.title-help:focus-visible .title-help-pop {
  opacity: 1;
  visibility: visible;
  transform: translateY(0);
}
</style>

<script setup lang="ts">
const route = useRoute()

// 页面标题：**一条规则表**同时供精确匹配与子路径回退使用。
// 曾经是「titles 字典 + 一长串 if (path.startsWith(...)) 兜底」，两边各写一遍，
// /groups 只加了菜单没加标题 → 设备分组页顶栏、面包屑、页签全显示成「概览」，
// 且和首页撞出两个都叫「概览」的页签。改成规则表后不再有第二处要同步。
const TITLE_RULES: ReadonlyArray<readonly [prefix: string, title: string]> = [
  ['/devices/', '设备详情'], // 必须排在 /devices 之前
  ['/devices', '设备台账'],
  ['/groups', '设备分组'],
  ['/upgrade', '程序管理'],
  ['/nginx', '前端管理'],
  ['/system', '系统管理'],
  ['/config', '终端配置'],
  ['/oplog', '操作日志'],
  ['/logs', '运行日志'],
  ['/accounts', '账号管理'],
  ['/roles', '角色权限'],
  ['/setup', '初始化指引']
]

/** 路径 → 标题。页签恢复时也走它，避免恢复出旧标题 */
function titleFor(path: string): string {
  if (path === '/') return '概览'
  // '/' 以外的规则：以 '/' 结尾的按前缀命中（/devices/ → 详情页），
  // 其余要求「整段相等」或「后接 /」，避免 /logs 吃掉 /logs-xxx
  const hit = TITLE_RULES.find(([prefix]) =>
    prefix.endsWith('/') ? path.startsWith(prefix) : path === prefix || path.startsWith(`${prefix}/`)
  )
  return hit?.[1] ?? '概览'
}

const pageTitle = computed(() => titleFor(route.path))

/** 页签标题：设备详情按台区分。否则开两台设备的详情，页签全叫「设备详情」，根本不知道点哪个。 */
function tabTitle(path: string): string {
  const base = titleFor(path)
  const m = /^\/devices\/([^/]+)$/.exec(path)
  if (!m) return base
  let id = m[1]
  try {
    id = decodeURIComponent(id)
  } catch { /* 非法转义原样显示 */ }
  return `${base} · ${id}`
}

// ---------- 多页签（导航 tab） ----------
interface AdminTab { path: string, title: string }

/** 页签落盘键。用 sessionStorage 而非 localStorage：刷新/前进后退能恢复，
 *  但两个浏览器窗口各用各的页签列表，不会互相覆盖。 */
const TABS_KEY = 'admin:tabs:v1'

/** 从 sessionStorage 恢复页签：脏数据一律丢弃，标题按当前规则表重算 */
function readStoredTabs(): AdminTab[] {
  if (!import.meta.client) return []
  try {
    const raw = sessionStorage.getItem(TABS_KEY)
    if (!raw) return []
    const list: unknown = JSON.parse(raw)
    if (!Array.isArray(list)) return []

    const paths: string[] = []
    for (const item of list as any[]) {
      const p = item?.path
      // 非法项、登录页、重复项都跳过；标题不信存储值，按规则表重算
      if (typeof p !== 'string' || !p.startsWith('/') || p.startsWith('/login')) continue
      if (paths.includes(p)) continue
      paths.push(p)
    }
    return paths.map(p => ({ path: p, title: tabTitle(p) }))
  } catch {
    return [] // 隐私模式 / 手动改坏 JSON：当作没有恢复
  }
}

const tabs = ref<AdminTab[]>(readStoredTabs())

/** 页签增删改后立即落盘，刷新才能恢复 */
watch(tabs, (list) => {
  if (!import.meta.client) return
  try {
    sessionStorage.setItem(TABS_KEY, JSON.stringify(list))
  } catch { /* 配额满/隐私模式：只是恢复不了，不影响本次使用 */ }
}, { deep: true })

/** 页签稳定键：设备详情按具体 id 独立成页签，其余按一级路径聚合 */
function tabKey(path: string): string {
  if (path.startsWith('/devices/')) return path
  const seg = path.split('/')[1] ?? ''
  return seg ? `/${seg}` : '/'
}

/** 路由变化时登记/更新页签 */
function syncTabs() {
  if (route.path.startsWith('/login')) return
  const key = tabKey(route.path)
  const title = tabTitle(route.path)
  const exist = tabs.value.find(t => t.path === key)
  if (exist) {
    exist.title = title
    return
  }
  tabs.value.push({ path: key, title })
}

watch(() => route.fullPath, syncTabs, { immediate: true })

/** 页面标题后的「?」说明：由各页 definePageMeta({ help: '...' }) 提供 */
const helpText = computed<string>(() => {
  const v = (route.meta as any)?.help
  return typeof v === 'string' ? v : ''
})

const isActiveTab = (t: AdminTab) => tabKey(route.path) === t.path

function goTab(t: AdminTab) {
  if (isActiveTab(t)) return
  navigateTo(t.path)
}

/** 关闭页签：若关的是当前页，则切到右邻/左邻/首个 */
function closeTab(t: AdminTab, e: MouseEvent) {
  e.stopPropagation()
  const i = tabs.value.findIndex(x => x.path === t.path)
  if (i < 0) return
  const wasActive = isActiveTab(t)
  tabs.value.splice(i, 1)
  if (wasActive) {
    const next = tabs.value[i] ?? tabs.value[i - 1] ?? tabs.value[0]
    navigateTo(next ? next.path : '/')
  }
}

/** 顶栏徽标与菜单显隐：身份来自 /api/admin/me（真实权限始终由服务端强制） */
const role = ref('')
const username = ref('')
const needsBootstrap = ref(false)
const roleLabel = ref('管理员')
const chipText = computed(() => (username.value ? `${username.value} · ${roleLabel.value}` : roleLabel.value))
const identityTitle = computed(() => {
  if (role.value === 'readonly') return '只读：可查看，不可下发 / 修改'
  if (username.value) return `账号登录：${username.value}（角色 ${roleLabel.value}）`
  return '管理员密钥登录（超级入口）'
})
async function refreshIdentity() {
  try {
    const me: any = await $fetch('/api/admin/me', {
      headers: { Authorization: `Bearer ${useCookie('adminToken').value ?? ''}` }
    })
    role.value = me?.data?.role ?? ''
    username.value = me?.data?.username ?? ''
    needsBootstrap.value = me?.data?.hasAccounts === false
    // 角色名称来自服务端（角色可自定义，本地不再维护一份映射）
    roleLabel.value = String(me?.data?.roleLabel ?? me?.data?.role ?? '') || '管理员'
  } catch { /* 未登录 / 取不到就按默认展示 */ }
}

onMounted(refreshIdentity)
// 「账号管理」页建号/停用后，横幅与徽标要跟着变 —— 路由变化时重拉一次身份
watch(() => route.path, () => { refreshIdentity() })

const onLogout = async () => {
  // 账号会话在服务端销毁（master-key 无会话实体，忽略失败）
  try { await $fetch('/api/admin/logout', { method: 'POST', headers: { Authorization: `Bearer ${useCookie('adminToken').value ?? ''}` } }) } catch { }
  useCookie('adminToken').value = null
  role.value = ''
  username.value = ''
  needsBootstrap.value = false
  roleLabel.value = '管理员'
  try { localStorage.removeItem('adminRole') } catch { /* 忽略 */ }
  // 退出即清空页签：下一个人登录不该看到上一个人开过哪些页
  tabs.value = []
  try {
    if (import.meta.client) sessionStorage.removeItem(TABS_KEY)
  } catch { /* 忽略 */ }
  await navigateTo('/login')
}
</script>