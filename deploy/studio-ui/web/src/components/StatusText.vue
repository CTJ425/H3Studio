<script setup lang="ts">
import type { Status } from '@/studio'

defineProps<{ status: Status, testid?: string }>()
</script>

<template>
  <span :data-testid="testid" class="text-sm" :class="status.error ? 'text-destructive' : 'text-muted-foreground'">{{ status.text }}</span>
</template>
