<template>
  <div class="shell">
    <aside class="sidebar">
      <div class="brand">
        <span class="brand-logo">自</span>
        <span class="brand-text">自助机后台</span>
      </div>
      <nav class="sidebar-nav">
        <NuxtLink to="/" class="nav-item">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
            <rect x="3" y="3" width="7" height="7" rx="1.5" />
            <rect x="14" y="3" width="7" height="7" rx="1.5" />
            <rect x="3" y="14" width="7" height="7" rx="1.5" />
            <rect x="14" y="14" width="7" height="7" rx="1.5" />
          </svg>
          <span>概览</span>
        </NuxtLink>
        <NuxtLink to="/devices" class="nav-item">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
            <rect x="2.5" y="4" width="19" height="13" rx="2" />
            <path d="M8 20h8M12 17v3" />
          </svg>
          <span>设备台账</span>
        </NuxtLink>
        <NuxtLink to="/upgrade" class="nav-item">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
            <path d="M12 15V3M7.5 7.5 12 3l4.5 4.5" />
            <path d="M4 15v3a3 3 0 0 0 3 3h10a3 3 0 0 0 3-3v-3" />
          </svg>
          <span>程序管理</span>
        </NuxtLink>
        <NuxtLink to="/nginx" class="nav-item">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
            <rect x="3" y="4" width="18" height="6" rx="2" />
            <rect x="3" y="14" width="18" height="6" rx="2" />
            <path d="M7 7h.01M7 17h.01" />
          </svg>
          <span>nginx 管理</span>
        </NuxtLink>
        <NuxtLink to="/system" class="nav-item">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
            <path d="M12 3v3M12 18v3M3 12h3M18 12h3M5.6 5.6l2.1 2.1M16.3 16.3l2.1 2.1M18.4 5.6l-2.1 2.1M7.7 16.3l-2.1 2.1" />
            <circle cx="12" cy="12" r="3.2" />
          </svg>
          <span>系统管理</span>
        </NuxtLink>
        <NuxtLink to="/config" class="nav-item">
          <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
            <path d="M4 6h16M4 12h16M4 18h16" />
            <circle cx="9" cy="6" r="2" />
            <circle cx="15" cy="12" r="2" />
            <circle cx="8" cy="18" r="2" />
          </svg>
          <span>终端配置</span>
        </NuxtLink>
      </nav>
      <div class="sidebar-foot">控制中心 · Admin</div>
    </aside>

    <div class="main">
      <header class="topbar">
        <div class="topbar-left">
          <h1 class="topbar-title">{{ pageTitle }}</h1>
          <div class="breadcrumb">首页<span v-if="pageTitle !== '概览'"> / {{ pageTitle }}</span></div>
        </div>
        <div class="topbar-right">
          <span class="user-chip"><span class="dot" />管理员</span>
          <button class="logout" @click="onLogout">退出登录</button>
        </div>
      </header>
      <main class="content">
        <div class="container">
          <slot />
        </div>
      </main>
    </div>
  </div>
</template>

<script setup lang="ts">
const route = useRoute()

const titles: Record<string, string> = {
  '/': '概览',
  '/devices': '设备台账',
  '/upgrade': '程序管理',
  '/nginx': 'nginx 管理',
  '/system': '系统管理',
  '/config': '终端配置'
}

const pageTitle = computed(() => {
  const path = route.path
  if (titles[path]) return titles[path]
  if (path.startsWith('/devices/')) return '设备详情'
  if (path.startsWith('/devices')) return '设备台账'
  if (path.startsWith('/upgrade')) return '程序管理'
  if (path.startsWith('/nginx')) return 'nginx 管理'
  if (path.startsWith('/system')) return '系统管理'
  if (path.startsWith('/config')) return '终端配置'
  return '概览'
})

const onLogout = async () => {
  useCookie('adminToken').value = null
  await navigateTo('/login')
}
</script>
