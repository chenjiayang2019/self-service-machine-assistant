<script setup lang="ts">
import { statusBadgeClass, statusText } from '~/composables/useFormat'

const props = defineProps<{ status?: string; label?: string }>()

const cls = computed(() => statusBadgeClass(props.status))
const text = computed(() => props.label ?? statusText(props.status))
</script>

<template>
  <span class="badge" :class="cls">{{ text }}</span>
</template>
