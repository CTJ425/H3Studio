<script setup lang="ts">
import { ToggleGroup, ToggleGroupItem } from '@/components/ui/toggle-group'

/** A single-choice button row that can never end up with nothing selected. */
defineProps<{ options: readonly { id: string, label: string, hint?: string }[], testid?: string }>()
const model = defineModel<string>({ required: true })

function pick(value: unknown) {
  if (typeof value === 'string' && value)
    model.value = value
}
</script>

<template>
  <ToggleGroup type="single" variant="outline" :spacing="2" :model-value="model" class="flex-wrap" :data-testid="testid" @update:model-value="pick">
    <ToggleGroupItem
      v-for="o in options" :key="o.id" :value="o.id" :title="o.hint" :data-value="o.id"
      class="px-3 data-[state=on]:border-primary data-[state=on]:bg-primary/15 data-[state=on]:text-foreground"
    >
      {{ o.label }}
    </ToggleGroupItem>
  </ToggleGroup>
</template>
