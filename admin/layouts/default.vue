<template>
  <div>
    <header class="topbar">
      <div class="topbar-inner">
        <span class="brand">自助机后台管理系统</span>
        <nav class="topnav">
          <NuxtLink to="/">概览</NuxtLink>
          <NuxtLink to="/devices">设备台账</NuxtLink>
          <NuxtLink to="/upgrade">升级管理</NuxtLink>
        </nav>
        <button class="logout" @click="onLogout">退出登录</button>
      </div>
    </header>
    <main class="container">
      <slot />
    </main>
  </div>
</template>

<script setup lang="ts">
const onLogout = async () => {
  useCookie('adminToken').value = null
  await navigateTo('/login')
}
</script>

<style scoped>
.logout {
  margin-left: auto;
  padding: 6px 14px;
  border: 1px solid #d0d0d0;
  border-radius: 6px;
  background: #fff;
  font-size: 13px;
  cursor: pointer;
}

.logout:hover {
  background: #f5f5f5;
}
</style>
