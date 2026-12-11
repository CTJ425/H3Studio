<script setup lang="ts">
/** One live number with a caption and (optionally) a sparkline or a fill bar below. */
defineProps<{ title: string, value: string, sub?: string, tone?: 'ok' | 'warn' | 'bad', testid?: string }>()
</script>

<template>
  <div class="flex flex-col gap-1 rounded-xl border border-foreground/5 bg-card/60 p-3" :data-testid="testid">
    <span class="text-xs text-muted-foreground">{{ title }}</span>
    <span class="font-mono text-xl font-semibold tabular-nums" :class="tone === 'bad' ? 'text-red-600 dark:text-red-400' : tone === 'warn' ? 'text-amber-600 dark:text-amber-300' : ''">{{ value }}</span>
    <span v-if="sub" class="truncate text-xs text-muted-foreground">{{ sub }}</span>
    <div class="mt-auto pt-1">
      <slot />
    </div>
  </div>
</template>
