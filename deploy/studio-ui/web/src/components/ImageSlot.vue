<script setup lang="ts">
import { ImagePlus, X } from '@lucide/vue'
import { ref } from 'vue'
import { toast } from 'vue-sonner'
import { Button } from '@/components/ui/button'
import { scaleImage } from '@/lib/image'

/** One optional image (data URL or a View URL of your own output): pick, paste-free drop, preview and clear. */
defineProps<{ label: string, hint?: string, testid?: string, disabled?: boolean }>()
const model = defineModel<string | null>({ required: true })
const input = ref<HTMLInputElement | null>(null)
const over = ref(false)

async function take(files: FileList | null | undefined) {
  const file = [...(files ?? [])].find(f => f.type.startsWith('image/'))
  if (!file)
    return
  try {
    model.value = await scaleImage(file, 1280, 0.92)
  }
  catch (e) {
    toast.error((e as Error).message)
  }
}
</script>

<template>
  <div class="flex flex-col gap-1.5" :data-testid="testid">
    <span class="text-sm text-muted-foreground">{{ label }}</span>
    <div
      class="relative flex h-28 w-40 items-center justify-center overflow-hidden rounded-lg border border-dashed transition-colors"
      :class="[over ? 'border-primary bg-primary/10' : 'border-foreground/15 bg-background/40', disabled ? 'opacity-40' : '']"
      @dragover.prevent="over = !disabled" @dragleave="over = false" @drop.prevent="over = false; !disabled && take($event.dataTransfer?.files)"
    >
      <template v-if="model">
        <img :src="model" class="size-full object-cover" alt="" data-testid="slot-image">
        <button class="absolute right-1 top-1 rounded-full bg-background/80 p-0.5 text-muted-foreground ring-1 ring-foreground/15 hover:text-foreground" title="移除" data-testid="slot-clear" @click="model = null">
          <X class="size-3.5" />
        </button>
      </template>
      <Button v-else variant="ghost" size="sm" :disabled="disabled" data-testid="slot-pick" @click="input?.click()">
        <ImagePlus /> 選圖或拖進來
      </Button>
      <input ref="input" type="file" accept="image/*" class="hidden" data-testid="slot-file" @change="e => { take((e.target as HTMLInputElement).files); (e.target as HTMLInputElement).value = '' }">
    </div>
    <span v-if="hint" class="max-w-40 text-xs text-muted-foreground">{{ hint }}</span>
  </div>
</template>
