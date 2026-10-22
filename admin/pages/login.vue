<script setup lang="ts">
import { errText } from '~/composables/useApi'
useHead({ title: '登录 - 自助机后台管理系统' })
definePageMeta({ layout: false })

const route = useRoute()
const token = ref('')
const loading = ref(false)
const message = ref('')
const messageOk = ref(false)

async function onSubmit() {
    // 从聊天/网页复制令牌时极易混入零宽空格(U+200B)、BOM(U+FEFF)、全角空格等不可见字符，
    // 其码点 >0xFF，会让 fetch 构造 Headers 时抛 "String contains non ISO-8859-1 code point"。
    // 令牌本身是可打印 ASCII（默认 64 位十六进制），这里统一剔除所有非可打印 ASCII 字符后再校验。
    const value = token.value.replace(/[^\x20-\x7E]/g, '').trim()
    if (!value) {
        message.value = '请输入管理令牌'
        messageOk.value = false
        return
    }
    loading.value = true
    message.value = ''
    try {
        // 用一次真实请求验证令牌（任务列表接口最轻量）
        await $fetch('/api/admin/upgrade/tasks', {
            headers: { Authorization: `Bearer ${value}` }
        })
        useCookie('adminToken', { sameSite: 'strict', maxAge: 60 * 60 * 12 }).value = value
        // 角色仅用于界面展示（顶栏徽标）；写权限始终由服务端中间件强制，这里存什么都绕不过
        let role = 'admin'
        try {
            const me: any = await $fetch('/api/admin/me', {
                headers: { Authorization: `Bearer ${value}` }
            })
            role = me?.data?.role ?? 'admin'
        } catch { /* 取不到就按管理员显示 */ }
        try { localStorage.setItem('adminRole', role) } catch { }
        const redirect = typeof route.query.redirect === 'string' ? route.query.redirect : '/'
        await navigateTo(redirect)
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
      <p class="sub">请输入管理令牌（位于服务器 <span class="mono">data/admin-token</span> 文件）</p>
      <p class="sub">只读令牌（可选，能看不能写）：<span class="mono">data/admin-token-readonly</span></p>
      <input v-model="token" type="password" placeholder="管理令牌" autocomplete="current-password" />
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
