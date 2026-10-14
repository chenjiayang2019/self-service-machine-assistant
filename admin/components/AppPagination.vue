<script setup lang="ts">
const props = withDefaults(
  defineProps<{ page: number; totalPages: number; total?: number }>(),
  { total: 0 }
)
const emit = defineEmits<{ (e: 'change', page: number): void }>()

const canPrev = computed(() => props.page > 1)
const canNext = computed(() => props.page < props.totalPages)

function go(target: number) {
  const next = Math.min(Math.max(1, target), props.totalPages)
  if (next !== props.page) emit('change', next)
}
</script>

<template>
  <div class="pager">
    <span class="pager-info">共 {{ total }} 条 · 第 {{ page }} / {{ totalPages }} 页</span>
    <div class="pager-btns">
      <button class="btn ghost" :disabled="!canPrev" @click="go(1)">首页</button>
      <button class="btn ghost" :disabled="!canPrev" @click="go(page - 1)">上一页</button>
      <button class="btn ghost" :disabled="!canNext" @click="go(page + 1)">下一页</button>
      <button class="btn ghost" :disabled="!canNext" @click="go(totalPages)">末页</button>
    </div>
  </div>
</template>
