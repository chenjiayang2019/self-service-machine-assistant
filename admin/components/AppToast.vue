<script setup lang="ts">
defineProps<{ text?: string; ok?: boolean }>()
</script>

<template>
  <div v-if="text" class="toast" :class="ok === false ? 'err' : 'ok'">{{ text }}</div>
</template>
