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
      </div>
    </header>
    <main class="container">
      <slot />
    </main>
  </div>
</template>
