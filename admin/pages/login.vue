<script setup lang="ts">
import { errText } from '~/composables/useApi'
useHead({ title: '登录 - 自助机后台管理系统' })
definePageMeta({ layout: false })

const route = useRoute()
const username = ref('')
const password = ref('')
const loading = ref(false)
const message = ref('')
const messageOk = ref(false)

async function finishLogin(value: string) {
  useCookie('adminToken', { sameSite: 'strict', maxAge: 60 * 60 * 12 }).value = value
  // 角色仅用于界面展示（顶栏徽标）；写权限始终由服务端中间件强制
  try {
    const me: any = await $fetch('/api/admin/me', { headers: { Authorization: `Bearer ${value}` } })
    try { localStorage.setItem('adminRole', me?.data?.role ?? 'admin') } catch { }
  } catch { /* 取不到就按默认展示 */ }
  const redirect = typeof route.query.redirect === 'string' ? route.query.redirect : '/'
  await navigateTo(redirect)
}

async function onSubmit() {
    loading.value = true
    message.value = ''
    try {
        const u = username.value.trim()
        // 管理员密钥（用户名留空或 admin）常从聊天/网页复制，易混入零宽空格/全角空格等
        // 不可见字符；这类字符码点 >0xFF 会让 fetch 构造 Headers 时直接抛错。
        // 只在密钥路径上过滤，账号密码保持原样（口令可能含非 ASCII）。
        const isMaster = !u || /^(admin|master)$/i.test(u)
        const p = isMaster ? password.value.replace(/[^\x20-\x7E]/g, '') : password.value
        if (!p) {
            message.value = isMaster ? '请输入管理密钥' : '请输入密码'
            messageOk.value = false
            return
        }
        // 一个入口两种身份：后端按「用户名 + 密码」判定是账号还是管理密钥（break-glass）
        const r: any = await $fetch('/api/admin/login', {
            method: 'POST',
            body: { username: u, password: p }
        })
        if (r.code !== 0) throw new Error(r.message || '登录失败')
        await finishLogin(r.data.token)
    } catch (err: any) {
        message.value = errText(err, '登录失败')
        messageOk.value = false
    } finally {
        loading.value = false
    }
}
</script>

<template>
  <div class="login-page">
    <form class="login-card" @submit.prevent="onSubmit">
      <h1>自助机后台管理系统</h1>
      <p class="sub">日常账号：输入用户名与密码（没有账号请管理员在「账号角色」页创建）。</p>
      <p class="sub">
        管理员（应急）：用户名填 <span class="mono">admin</span>，密码填服务器
        <span class="mono">data/admin-token</span> 里的管理密钥。
      </p>
      <input v-model="username" placeholder="用户名（管理员填 admin）" autocomplete="username" />
      <input v-model="password" type="password" placeholder="密码 / 管理员密钥" autocomplete="current-password" />
      <button type="submit" :disabled="loading">{{ loading ? '验证中...' : '登录' }}</button>
      <span v-if="message" class="msg" :class="{ ok: messageOk }">{{ message }}</span>
    </form>
  </div>
</template>

<style scoped>
.login-page {
  min-height: 100vh;
  display: flex;
  align-items: center;
  justify-content: center;
  background: #f5f6f8;
}

.login-card {
  width: 360px;
  padding: 32px;
  background: #fff;
  border: 1px solid #e6e6e6;
  border-radius: 10px;
  display: flex;
  flex-direction: column;
  gap: 14px;
}

.login-card h1 {
  font-size: 18px;
  margin: 0;
}

.sub {
  font-size: 12px;
  color: #767676;
  margin: 0;
}

.mono {
  font-family: monospace;
}

input {
  padding: 10px 12px;
  border: 1px solid #d0d0d0;
  border-radius: 6px;
  font-size: 14px;
}

button {
  padding: 10px;
  border: none;
  border-radius: 6px;
  background: #0067c0;
  color: #fff;
  font-size: 14px;
  cursor: pointer;
}

button:disabled {
  opacity: 0.6;
  cursor: not-allowed;
}

.msg {
  font-size: 12px;
  color: #d13438;
}

.msg.ok {
  color: #0f7b0f;
}

</style>
