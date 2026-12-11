<script setup lang="ts">
/** A thin fill bar for "used of total" (VRAM, RAM, context). */
defineProps<{ percent: number }>()
</script>

<template>
  <div class="h-2 overflow-hidden rounded-full bg-foreground/10">
    <div class="h-full rounded-full bg-primary transition-[width] duration-500" :style="{ width: `${Math.min(100, Math.max(0, percent))}%` }" />
  </div>
</template>
