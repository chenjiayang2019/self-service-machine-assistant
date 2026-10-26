<script setup lang="ts">
import { errText } from '~/composables/useApi'
useHead({ title: '初始化指引 - 自助机后台管理系统' })
definePageMeta({
  keepalive: true,
  help: '首次部署后的初始化清单：每一步都显示真实状态（不是静态文案），可直接执行只读令牌、终端密钥模式、立即备份等初始化动作。完成后按第 8 步的清单验证。'
})

const { $api } = useNuxtApp()
const { notify } = useToast()
const { confirm } = useConfirm()

const { data: statusData, refresh } = await useFetch<any>('/api/admin/setup/status', {
  default: () => null,
  $fetch: $api
})
const s = computed<any>(() => statusData.value?.data ?? {})
const loading = ref(false)

async function reload() {
  loading.value = true
  try { await refresh() } finally { loading.value = false }
}

// ---------- 完成判定 ----------
const dbDone = computed(() => !!s.value.server?.schemaReady)
const loginDone = computed(() => !!s.value.identity?.kind)
const accountDone = computed(() => Number(s.value.accounts?.admins ?? 0) > 0)
const backupDone = computed(() => {
  const at = s.value.backup?.lastAt
  if (!at) return false
  return Date.now() - new Date(at).getTime() < 24 * 3600_000
})
const deviceDone = computed(() => Number(s.value.devices?.total ?? 0) > 0)

// 第 8 步：验证演练清单（本地记录，纯提示性质）
const CHECKS = [
  '用另一个角色（如只读）登录，确认菜单变少、写操作被 403',
  '跑一次 scripts/verify.sh，七关全绿',
  '演练一次备份恢复（或确认备份文件可打开）'
]
const doneChecks = ref<number[]>([])
onMounted(() => {
  try {
    doneChecks.value = JSON.parse(localStorage.getItem('setupChecks') ?? '[]')
  } catch { doneChecks.value = [] }
})
function toggleCheck(i: number) {
  doneChecks.value = doneChecks.value.includes(i)
    ? doneChecks.value.filter(x => x !== i)
    : [...doneChecks.value, i]
  try { localStorage.setItem('setupChecks', JSON.stringify(doneChecks.value)) } catch { }
}
const checklistDone = computed(() => CHECKS.every((_, i) => doneChecks.value.includes(i)))
const verifyDone = computed(() => selfCheck.value?.ok === true || checklistDone.value)

const steps = computed(() => [
  { done: dbDone.value, required: true },
  { done: loginDone.value, required: true },
  { done: accountDone.value, required: true },
  { done: !!s.value.readonlyToken?.configured, required: false },
  { done: s.value.terminalKey?.mode === 'hard', required: false },
  { done: backupDone.value, required: true },
  { done: deviceDone.value, required: true },
  { done: verifyDone.value, required: true }
])
const requiredTotal = computed(() => steps.value.filter(x => x.required).length)
const requiredDone = computed(() => steps.value.filter(x => x.required && x.done).length)
const progress = computed(() => Math.round((requiredDone.value / requiredTotal.value) * 100))

// ---------- 动作：只读令牌 ----------
const roDialog = ref(false)
const roToken = ref('')
const busyAction = ref('')
const selfCheck = ref<any>(null)
const history = ref<any[]>([])
const scBusy = ref(false)

async function loadHistory() {
  try {
    const r: any = await $api('/api/admin/setup/self-checks?limit=10')
    history.value = r?.data?.items ?? []
  } catch { history.value = [] }
}
onMounted(loadHistory)

async function runSelfCheck() {
  scBusy.value = true
  try {
    const r: any = await $api('/api/admin/setup/self-check', { method: 'POST' })
    if (r.code !== 0) throw new Error(r.message || '自检失败')
    selfCheck.value = r.data
    notify(r.data?.ok ? '自检通过：全部检查项正常' : '自检完成：有检查项未通过，详见下方')
    await Promise.all([reload(), loadHistory()])
  } catch (e: any) {
    notify(errText(e, '自检失败'), false)
  } finally {
    scBusy.value = false
  }
}

async function genReadonly() {
  busyAction.value = 'ro'
  try {
    const r: any = await $api('/api/admin/setup/readonly-token', { method: 'POST', body: { action: 'generate' } })
    if (r.code !== 0) throw new Error(r.message || '生成失败')
    roToken.value = r.data?.token ?? ''
    roDialog.value = true
    await reload()
  } catch (e: any) {
    notify(errText(e, '生成只读令牌失败'), false)
  } finally {
    busyAction.value = ''
  }
}

async function revokeReadonly() {
  const ok = await confirm('吊销只读令牌？使用该令牌的登录会立即失效（不影响账号）。', '吊销只读令牌')
  if (!ok) return
  busyAction.value = 'ro'
  try {
    const r: any = await $api('/api/admin/setup/readonly-token', { method: 'POST', body: { action: 'revoke' } })
    if (r.code !== 0) throw new Error(r.message || '吊销失败')
    notify('只读令牌已吊销')
    await reload()
  } catch (e: any) {
    notify(errText(e, '吊销失败'), false)
  } finally {
    busyAction.value = ''
  }
}

async function copyToken() {
  try {
    await navigator.clipboard.writeText(roToken.value)
    notify('已复制（此串只显示这一次）')
  } catch {
    notify('复制失败，请手动选中复制', false)
  }
}

// ---------- 动作：终端密钥模式 ----------
async function switchTerminalKey(mode: 'soft' | 'hard') {
  const missing = Number(s.value.terminalKey?.missingAudits7d ?? 0)
  const tip = mode === 'hard'
    ? `切到硬模式后，未携带终端密钥的请求一律 401。\n` +
      (missing > 0
        ? `\n⚠️ 近 7 天还有 ${missing} 条「终端密钥缺失」审计——说明仍有终端没升级，切了它们会失联。\n`
        : '\n近 7 天没有缺失审计，说明集群终端都已携带密钥。\n') +
      '\n确认切换？'
    : '切回软模式：缺密钥的请求会被放行并记审计（灰度默认）。确认切换？'
  const ok = await confirm(tip, mode === 'hard' ? '切到硬模式' : '切回软模式')
  if (!ok) return
  busyAction.value = 'tk'
  try {
    const r: any = await $api('/api/admin/setup/terminal-key', { method: 'POST', body: { mode } })
    if (r.code !== 0) throw new Error(r.message || '切换失败')
    notify(mode === 'hard' ? '已切到硬模式（未带密钥 401）' : '已切回软模式')
    await reload()
  } catch (e: any) {
    notify(errText(e, '切换失败'), false)
  } finally {
    busyAction.value = ''
  }
}

// ---------- 动作：立即备份 ----------
async function backupNow() {
  busyAction.value = 'bk'
  try {
    const r: any = await $api('/api/admin/setup/backup', { method: 'POST' })
    if (r.code !== 0) throw new Error(r.message || '备份失败')
    notify(`备份完成：${r.data?.file}（${(Number(r.data?.size ?? 0) / 1024 / 1024).toFixed(2)} MB）`)
    await reload()
  } catch (e: any) {
    notify(errText(e, '备份失败'), false)
  } finally {
    busyAction.value = ''
  }
}

const fmtTime = (iso?: string | null) => (iso ? new Date(iso).toLocaleString() : '-')
const fmtUptime = (sec?: number) => {
  const v = Number(sec ?? 0)
  if (v < 60) return `${v} 秒`
  if (v < 3600) return `${Math.floor(v / 60)} 分钟`
  return `${Math.floor(v / 3600)} 小时 ${Math.floor((v % 3600) / 60)} 分`
}
</script>

<template>
  <div>
    <div class="page-head">
      <h1>初始化指引</h1>
      <span class="muted">首次部署后按顺序走完即可投入使用；每步状态来自服务端实时探测</span>
      <span style="flex: 1"></span>
      <el-button :loading="loading" @click="reload">重新检测</el-button>
    </div>

    <el-card shadow="never" class="mb">
      <div class="progress-row">
        <span>必做步骤进度</span>
        <el-progress :percentage="progress" :stroke-width="10" style="flex: 1; margin: 0 16px;" />
        <b>{{ requiredDone }} / {{ requiredTotal }}</b>
      </div>
      <p class="muted tip">只读令牌与终端密钥硬模式为「可选/建议」项，不计入进度。</p>
    </el-card>

    <!-- 1. 服务与数据库 -->
    <el-card shadow="never" class="mb step">
      <div class="step-head">
        <span class="idx">1</span>
        <b>服务与数据库</b>
        <el-tag size="small" :type="dbDone ? 'success' : 'danger'" effect="plain">{{ dbDone ? '已完成' : '待处理' }}</el-tag>
        <span class="muted">驱动 {{ s.server?.dbDriver || '-' }} · schema v{{ s.server?.schemaVersion }}/{{ s.server?.latestSchema }} · 已运行 {{ fmtUptime(s.server?.uptimeSec) }}</span>
      </div>
      <p class="desc">
        默认 SQLite（<span class="mono">data/admin.db</span>，零配置）。切 PostgreSQL / MySQL 用环境变量：
        <span class="mono">NUXT_DB_DRIVER</span> + <span class="mono">NUXT_DB_PG</span> /
        <span class="mono">NUXT_DB_MYSQL</span>（均实验性，需先装 pg / mysql2）。
      </p>
      <p class="hint">✅ 完成标志：schema 版本追上最新（空库首次启动会自动建表）。切库后先看日志：
        <span class="mono">[store] 迁移 vN &lt;名称&gt;：已应用</span>，任一条失败会回滚并抛错。</p>
    </el-card>

    <!-- 2. 管理员登录 -->
    <el-card shadow="never" class="mb step">
      <div class="step-head">
        <span class="idx">2</span>
        <b>管理员登录</b>
        <el-tag size="small" :type="loginDone ? 'success' : 'danger'" effect="plain">{{ loginDone ? '已完成' : '待处理' }}</el-tag>
        <span class="muted">当前身份：
          <template v-if="s.identity?.kind === 'master'">管理员密钥（超级入口）</template>
          <template v-else-if="s.identity?.kind === 'session'">{{ s.identity?.username }}（{{ s.identity?.role }}）</template>
          <template v-else>只读令牌</template>
        </span>
      </div>
      <p class="desc">
        登录只有一个表单：用户名 + 密码。管理员填用户名 <span class="mono">admin</span>、密码填服务器
        <span class="mono">data/admin-token</span> 里的密钥；日常账号填自己的用户名密码。
      </p>
      <p class="hint">🔑 密钥是 break-glass：全权限、不走账号表、永不失效——只用于应急与初始化。</p>
    </el-card>

    <!-- 3. 创建管理员账号 -->
    <el-card shadow="never" class="mb step">
      <div class="step-head">
        <span class="idx">3</span>
        <b>创建管理员账号</b>
        <el-tag size="small" :type="accountDone ? 'success' : 'warning'" effect="plain">{{ accountDone ? '已完成' : '待处理' }}</el-tag>
        <span class="muted">账号 {{ s.accounts?.total || 0 }} 个，其中管理员 {{ s.accounts?.admins || 0 }} 个</span>
      </div>
      <p class="desc">
        给具体的人建降权账号（运维 / 只读），操作日志才能按人归因。停用账号会立即作废其全部会话。
      </p>
      <p class="hint">👥 建议至少两个管理员账号，避免单点（忘记密码/误停用）。</p>
      <el-button type="primary" size="small" @click="navigateTo('/accounts')">去「账号管理」创建 →</el-button>
    </el-card>

    <!-- 4. 只读令牌（可选） -->
    <el-card shadow="never" class="mb step">
      <div class="step-head">
        <span class="idx">4</span>
        <b>只读令牌</b>
        <el-tag size="small" type="info" effect="plain">可选</el-tag>
        <el-tag size="small" :type="s.readonlyToken?.configured ? 'success' : 'info'" effect="plain">
          {{ s.readonlyToken?.configured ? '已配置' : '未配置' }}
        </el-tag>
      </div>
      <p class="desc">
        给只读用户的一串独立令牌（<span class="mono">data/admin-token-readonly</span>）：能看全部页面、任何写操作 403。
        与「只读角色账号」的区别：这是快捷通道，不需要建账号。
      </p>
      <p class="hint">🔐 生成后明文只显示一次；删除文件/点吊销即时生效（每请求重读，不走缓存）。</p>
      <div class="actions">
        <el-button v-if="!s.readonlyToken?.configured" type="primary" size="small" :loading="busyAction === 'ro'" @click="genReadonly">生成只读令牌</el-button>
        <el-button v-else size="small" :loading="busyAction === 'ro'" @click="genReadonly">重新生成（旧令牌失效）</el-button>
        <el-button v-if="s.readonlyToken?.configured" size="small" type="danger" plain :loading="busyAction === 'ro'" @click="revokeReadonly">吊销</el-button>
      </div>
    </el-card>

    <!-- 5. 终端密钥模式 -->
    <el-card shadow="never" class="mb step">
      <div class="step-head">
        <span class="idx">5</span>
        <b>终端密钥模式</b>
        <el-tag size="small" type="info" effect="plain">建议</el-tag>
        <el-tag size="small" :type="s.terminalKey?.mode === 'hard' ? 'success' : 'warning'" effect="plain">
          {{ s.terminalKey?.mode === 'hard' ? '硬模式（缺密钥 401）' : '软模式（缺密钥放行+审计）' }}
        </el-tag>
        <span class="muted">近 7 天「终端密钥缺失」审计：{{ s.terminalKey?.missingAudits7d ?? 0 }} 条</span>
      </div>
      <p class="desc">
        终端出站请求带 <span class="mono">X-Terminal-Key</span>（读主程序 settings.xml）。软模式兼容旧终端，
        硬模式拒绝所有未带密钥的请求。
      </p>
      <p class="hint">⚠️ 切硬模式的前提：上面计数已归零（说明集群终端全部升级）。切早了会让旧终端失联。</p>
      <div class="actions">
        <el-button v-if="s.terminalKey?.mode !== 'hard'" type="warning" size="small" :loading="busyAction === 'tk'" @click="switchTerminalKey('hard')">切到硬模式</el-button>
        <el-button v-else size="small" :loading="busyAction === 'tk'" @click="switchTerminalKey('soft')">切回软模式</el-button>
      </div>
    </el-card>

    <!-- 6. 数据备份 -->
    <el-card shadow="never" class="mb step">
      <div class="step-head">
        <span class="idx">6</span>
        <b>数据备份</b>
        <el-tag size="small" :type="backupDone ? 'success' : 'warning'" effect="plain">{{ backupDone ? '24 小时内已有备份' : '待处理' }}</el-tag>
        <span class="muted">最近备份 {{ fmtTime(s.backup?.lastAt) }} · 共 {{ s.backup?.count || 0 }} 份</span>
      </div>
      <p class="desc">
        计划任务 <span class="mono">SSM-Admin-DBBackup</span> 每天 03:30 自动做 VACUUM INTO 快照，保留 14 份；
        SQLite 也可在这里立即备份（PG / MySQL 请用 pg_dump / mysqldump）。
      </p>
      <p class="hint">💾 恢复：停服务 → 用备份覆盖 data/admin.db（删 -wal/-shm）→ 启动。</p>
      <div class="actions">
        <el-button type="primary" size="small" :loading="busyAction === 'bk'" @click="backupNow">立即备份</el-button>
      </div>
    </el-card>

    <!-- 7. 终端接入 -->
    <el-card shadow="never" class="mb step">
      <div class="step-head">
        <span class="idx">7</span>
        <b>终端接入</b>
        <el-tag size="small" :type="deviceDone ? 'success' : 'warning'" effect="plain">{{ deviceDone ? '已完成' : '待处理' }}</el-tag>
        <span class="muted">设备 {{ s.devices?.total || 0 }} 台，近 5 分钟在线 {{ s.devices?.online || 0 }} 台</span>
      </div>
      <p class="desc">
        终端启动后会向 <span class="mono">/api/terminal/*</span> 上报状态并拉取任务。没有设备就先在终端部署主程序并配置服务器地址。
      </p>
      <p class="hint">📡 拉取模型：终端每 30 秒主动拉任务，控制中心从不反连——终端可在 NAT 后。</p>
      <el-button size="small" @click="navigateTo('/devices')">查看设备台账 →</el-button>
    </el-card>

    <!-- 8. 完成验证 -->
    <el-card shadow="never" class="mb step">
      <div class="step-head">
        <span class="idx">8</span>
        <b>完成验证</b>
        <el-tag size="small" :type="verifyDone ? 'success' : 'warning'" effect="plain">{{ verifyDone ? '已完成' : '待演练' }}</el-tag>
        <span class="muted">建议逐项打勾（本机记录，仅提示用）</span>
      </div>
      <div class="actions" style="margin: 4px 0 10px;">
        <el-button type="primary" size="small" :loading="scBusy" @click="runSelfCheck">一键自检</el-button>
        <span v-if="selfCheck" class="muted" style="font-size: 12px;">
          {{ selfCheck.ok ? '全部通过' : '有未通过项' }} · {{ fmtTime(selfCheck.finishedAt) }}
        </span>
      </div>

      <el-table v-if="selfCheck" :data="selfCheck.items" size="small" stripe style="margin-bottom: 10px;">
        <el-table-column label="检查项" width="200">
          <template #default="{ row }">{{ row.label }}</template>
        </el-table-column>
        <el-table-column label="结果" width="90">
          <template #default="{ row }">
            <el-tag size="small" :type="row.ok ? 'success' : 'danger'" effect="plain">{{ row.ok ? '通过' : '未通过' }}</el-tag>
          </template>
        </el-table-column>
        <el-table-column label="说明" min-width="320">
          <template #default="{ row }"><span class="muted" style="font-size: 12.5px;">{{ row.detail }}</span></template>
        </el-table-column>
      </el-table>
      <p v-if="selfCheck?.tokenDetail" class="hint">🔑 {{ selfCheck.tokenDetail }}</p>

      <template v-if="history.length">
        <p class="hint" style="margin-top: 12px;">最近自检（只留最近 50 次，判断「一直稳定绿」还是「刚变绿」）：</p>
        <el-table :data="history" size="small" stripe style="margin-bottom: 10px;">
          <el-table-column label="时间" width="180">
            <template #default="{ row }"><span class="muted" style="font-size: 12.5px;">{{ fmtTime(row.ts) }}</span></template>
          </el-table-column>
          <el-table-column label="结果" width="90">
            <template #default="{ row }">
              <el-tag size="small" :type="row.ok ? 'success' : 'danger'" effect="plain">{{ row.ok ? '通过' : '未通过' }}</el-tag>
            </template>
          </el-table-column>
          <el-table-column label="未通过项" min-width="220">
            <template #default="{ row }">
              <span class="muted" style="font-size: 12.5px;">{{ row.failed.length ? row.failed.join('、') : '—' }}</span>
            </template>
          </el-table-column>
          <el-table-column label="操作者" width="130">
            <template #default="{ row }"><span class="mono muted">{{ row.actor || '-' }}</span></template>
          </el-table-column>
        </el-table>
      </template>

      <p class="hint" style="margin-top: 10px;">建议再人工演练三项（自检覆盖不到「人」这一侧）：</p>
      <ul class="checks">
        <li v-for="(c, i) in CHECKS" :key="i">
          <el-checkbox :model-value="doneChecks.includes(i)" @change="toggleCheck(i)">{{ c }}</el-checkbox>
        </li>
      </ul>
      <p class="hint">🧪 全量自检：<span class="mono">bash scripts/verify.sh</span>（7 关：源码审计 / 凭据审计 / 棘轮 / 终端构建 / 单测+迁移+方言+tsc / 契约 / UI 冒烟）。</p>
    </el-card>

    <!-- 常见问题 -->
    <el-card shadow="never">
      <template #header><div class="card-head"><span>常见问题</span></div></template>
      <el-collapse>
        <el-collapse-item title="忘记管理密钥 / 密钥文件丢了怎么办？" name="1">
          <p>密钥在服务器 <span class="mono">admin/data/admin-token</span>；也可用环境变量 <span class="mono">NUXT_ADMIN_TOKEN</span> 指定。
            文件确实丢了：删除该文件后重启服务会重新生成一个（旧密钥同时失效），用新密钥登录。
            注意：这一步会打断所有用旧密钥的登录。</p>
        </el-collapse-item>
        <el-collapse-item title="账号全被停用 / 管理员密码都忘了？" name="2">
          <p>用 <span class="mono">admin</span> + 管理密钥登录（break-glass，不依赖账号表），到「账号管理」页重置密码或启用账号。
            这也是不建议把密钥日常分发出去的原因——它是最后的兜底。</p>
        </el-collapse-item>
        <el-collapse-item title="切到 PostgreSQL / MySQL 后起不来？" name="3">
          <p>先看启动日志里第一条失败的迁移：<span class="mono">[store] 迁移 vN …</span> 之后会回滚并抛错。
            常见原因：没装驱动包（pg / mysql2）、连接串错、库为空但账号无建表权限。
            应急：把 <span class="mono">NUXT_DB_DRIVER</span> 去掉用回 SQLite（数据不会自动迁移）。</p>
        </el-collapse-item>
        <el-collapse-item title="终端密钥切硬模式后旧终端失联？" name="4">
          <p>立刻在本页「切回软模式」（或删除 <span class="mono">data/terminal-key-required</span>）。
            软模式下缺密钥请求会放行并记审计，等终端升级到会发送 <span class="mono">X-Terminal-Key</span> 的版本、
            且审计计数归零后再切。</p>
        </el-collapse-item>
        <el-collapse-item title="只读令牌和「只读」角色账号有什么区别？" name="5">
          <p>只读令牌是一串独立密钥，不占账号、适合临时只读（看板/巡检）；只读角色账号有用户名、能归因到人、
            可停用可重置。正式协作建议用账号，令牌只做应急或临时查看。</p>
        </el-collapse-item>
        <el-collapse-item title="怎样确认备份真的可用？" name="6">
          <p>备份是 SQLite 的 VACUUM INTO 快照（一致、可直接打开）。演练：把备份文件复制到临时目录，
            用任意 SQLite 工具打开并数表；或停服务替换 <span class="mono">data/admin.db</span> 后启动验证登录。
            计划任务每天 03:30 自动备份，保留 14 份。</p>
        </el-collapse-item>
      </el-collapse>
    </el-card>

    <!-- 只读令牌结果 -->
    <el-dialog v-model="roDialog" title="只读令牌（只显示这一次）" width="560px">
      <p class="muted" style="margin-top: 0;">把它交给只读用户；关闭后无法再查看，只能重新生成（旧令牌会失效）。</p>
      <el-input :model-value="roToken" readonly class="mono" />
      <template #footer>
        <el-button @click="copyToken">复制</el-button>
        <el-button type="primary" @click="roDialog = false">我已保存</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.page-head { display: flex; align-items: center; gap: 12px; margin-bottom: 16px; }
.page-head h1 { margin: 0; font-size: 20px; white-space: nowrap; flex-shrink: 0; }
.page-head .muted { font-size: 13px; min-width: 0; }
.mb { margin-bottom: 16px; }
.progress-row { display: flex; align-items: center; gap: 8px; font-size: 13px; }
.tip { margin: 8px 0 0; font-size: 12px; color: var(--muted, #94a3b8); }
.step-head { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; }
.step-head .idx {
  width: 22px; height: 22px; border-radius: 50%; background: var(--el-color-primary, #409eff);
  color: #fff; font-size: 12px; display: inline-flex; align-items: center; justify-content: center;
}
.step-head .muted { font-size: 12.5px; color: var(--muted, #94a3b8); }
.desc { font-size: 13px; margin: 10px 0 6px; line-height: 1.7; }
.hint { font-size: 12.5px; color: var(--muted, #94a3b8); margin: 0 0 6px; line-height: 1.6; }
.actions { margin-top: 6px; display: flex; gap: 8px; }
.checks { margin: 10px 0 6px; padding-left: 0; list-style: none; }
.checks li { margin-bottom: 4px; }
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
.card-head { display: flex; align-items: center; gap: 10px; }
</style>
