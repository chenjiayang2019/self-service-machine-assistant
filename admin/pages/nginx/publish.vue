<template>
  <div>
    <div class="page-head">
      <h1>发布网页包</h1>
      <span class="muted">上传前端包并选择范围；部署在终端空闲时执行，服务端按清单做差异化</span>
      <span style="flex: 1"></span>
      <el-button @click="navigateTo('/nginx')">返回列表</el-button>
    </div>

    <el-card shadow="never" class="pub-card">
      <el-form label-width="110px" class="pub-form">
        <el-form-item label="版本号" required class="half">
          <el-input v-model="form.version" placeholder="如 1.3.0（必须大于线上版本）" />
        </el-form-item>

        <el-form-item label="发布范围" required class="half">
          <el-radio-group v-model="form.scopeType">
            <el-radio-button value="deviceIds">指定设备</el-radio-button>
            <el-radio-button value="all">全部终端</el-radio-button>
          </el-radio-group>
        </el-form-item>

        <el-form-item label="前端包" required class="full">
          <el-upload
            :show-file-list="false"
            :http-request="doUpload"
            accept=".zip"
            drag
            style="width: 100%;"
          >
            <div v-if="!pkg" style="padding: 18px 0;">
              <div>点击或拖拽 zip 包到此处上传</div>
              <div class="muted" style="font-size: 12px; margin-top: 4px;">服务端会与线上清单做差异比对并计算 SHA-256</div>
            </div>
            <div v-else style="padding: 10px 0; text-align: left;">
              <div>
                已上传：<b>{{ pkg.name }}</b>
                <el-tag size="small" type="success" style="margin-left: 8px;">{{ fmtPackageSize(pkg.size) }}</el-tag>
              </div>
              <div class="muted mono" style="font-size: 12px; margin-top: 4px;">SHA-256: {{ pkg.sha256 }}</div>
              <div v-if="diffText" style="margin-top: 4px;">
                <el-tag size="small" type="success">+{{ diff.added }}</el-tag>
                <el-tag size="small" type="warning" style="margin-left: 4px;">~{{ diff.changed }}</el-tag>
                <el-tag size="small" type="danger" style="margin-left: 4px;">-{{ diff.removed }}</el-tag>
                <span class="muted" style="font-size: 12px; margin-left: 6px;">与线上清单的差异</span>
              </div>
              <el-button link type="primary" size="small" style="margin-top: 4px;" @click.stop="resetPkg">重新选择</el-button>
            </div>
          </el-upload>
        </el-form-item>

        <el-form-item v-if="form.scopeType === 'deviceIds'" label="选择设备" class="full">
          <el-select v-model="form.deviceIds" multiple filterable placeholder="搜索并选择设备" style="width: 100%;">
            <el-option v-for="d in devices" :key="d.deviceId" :value="d.deviceId" :label="`${d.deviceName || d.deviceId}（${d.deviceId}）`" />
          </el-select>
        </el-form-item>
      </el-form>

      <div style="display: flex; justify-content: flex-end; gap: 10px; margin-top: 8px;">
        <el-button @click="navigateTo('/nginx')">取消</el-button>
        <el-button type="primary" :loading="busy" :disabled="!canSubmit" @click="submit">创建部署任务</el-button>
      </div>
    </el-card>
  </div>
</template>

<script setup lang="ts">
import { fmtPackageSize } from '~/composables/useFormat'
useHead({ title: '发布网页包' })

const { notify } = useToast()

definePageMeta({ help: '上传前端包并创建部署任务。部署在终端空闲时执行；服务端按上次清单做差异化，只传输变化部分。' })

const diff = reactive({ added: 0, changed: 0, removed: 0 })

// 范围选择与发布请求：composables/usePublishForm.ts（三个发布页共用；nginx 不支持按分组）
const { form, devices, scopeReady, applyScope, send, busy } = await usePublishForm({
  defaultScope: 'deviceIds',
  extra: { version: '' }
})
// 前端包上传：composables/usePackageUpload.ts（与升级包共用，多带一份差分统计）
const { pkg, doUpload, resetPkg } = usePackageUpload('/api/admin/nginx/upload', {
  toast: '前端包已上传',
  onDone: (d: any) => {
    diff.added = d.diff?.addedCount ?? 0
    diff.changed = d.diff?.changedCount ?? 0
    diff.removed = d.diff?.removedCount ?? 0
  },
  onReset: () => { diff.added = diff.changed = diff.removed = 0 }
})

const canSubmit = computed(() => !!(form.version.trim() && pkg.value && scopeReady.value))

const diffText = computed(() => diff.added || diff.changed || diff.removed)

async function submit() {
  if (!pkg.value) { notify('请先上传前端包', false); return }
  const payload: Record<string, any> = {
    version: form.version.trim(),
    packageUrl: pkg.value.packageUrl,
    sha256: pkg.value.sha256
  }
  applyScope(payload)

  await send(payload, {
    url: '/api/admin/nginx/publish-web',
    successText: '部署任务 {id} 已创建',
    redirect: '/nginx',
    fallbackError: '发布失败'
  })
}
</script>

<style scoped>
.page-head { display: flex; align-items: center; gap: 12px; margin-bottom: 16px; }
.page-head h1 { margin: 0; font-size: 20px; white-space: nowrap; flex-shrink: 0; }
.page-head .muted { font-size: 13px; min-width: 0; }
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
</style>
<style scoped>
/* 铺满全宽 + 双列表单 */
.pub-card { width: 100%; }
.pub-form { display: grid; grid-template-columns: 1fr 1fr; column-gap: 28px; }
.pub-form :deep(.el-form-item.full) { grid-column: 1 / -1; }
.mono { font-family: ui-monospace, monospace; font-size: 12px; }
.muted { color: var(--muted, #94a3b8); }
</style>
