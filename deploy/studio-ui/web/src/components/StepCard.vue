<script setup lang="ts">
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'

defineProps<{ n: number, title: string, description?: string }>()
</script>

<template>
  <Card class="border-foreground/5 bg-card/70 backdrop-blur">
    <CardHeader>
      <CardTitle class="flex items-center gap-3 text-base">
        <span class="flex size-7 items-center justify-center rounded-full bg-primary text-sm font-semibold text-primary-foreground">{{ n }}</span>
        {{ title }}
      </CardTitle>
      <CardDescription v-if="description" class="pl-10">
        {{ description }}
      </CardDescription>
    </CardHeader>
    <CardContent class="flex flex-col gap-4">
      <slot />
    </CardContent>
  </Card>
</template>
