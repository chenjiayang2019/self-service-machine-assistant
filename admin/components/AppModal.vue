<script setup lang="ts">
withDefaults(defineProps<{ open?: boolean; title?: string; width?: string }>(), {
  open: false,
  title: '',
  width: '720px'
})
const emit = defineEmits<{ (e: 'close'): void }>()
</script>

<template>
  <div v-if="open" class="modal-mask" @click.self="emit('close')">
    <div class="modal" :style="{ maxWidth: width }">
      <div class="modal-head">
        <h3>{{ title }}</h3>
        <button class="modal-close" type="button" @click="emit('close')">×</button>
      </div>
      <div class="modal-body">
        <slot />
      </div>
      <div v-if="$slots.footer" class="modal-foot">
        <slot name="footer" />
      </div>
    </div>
  </div>
</template>
