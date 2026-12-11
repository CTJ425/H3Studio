<script setup lang="ts">
import { FileAudio, FileVideo, X } from '@lucide/vue'
import { computed, ref } from 'vue'
import { toast } from 'vue-sonner'
import { Button } from '@/components/ui/button'

/** One video or audio file, kept as a data URL: pick or drop, a small player, clear. A voice slot also takes a video (its sound is used). */
const props = defineProps<{ kind: 'video' | 'audio', label: string, hint?: string, testid?: string, maxMb?: number }>()
const model = defineModel<string | null>({ required: true })
const name = defineModel<string>('name', { default: '' })
const input = ref<HTMLInputElement | null>(null)
const over = ref(false)
const accept = computed(() => props.kind === 'video' ? 'video/*' : 'audio/*,video/*')

function read(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const r = new FileReader()
    r.onload = () => resolve(r.result as string)
    r.onerror = () => reject(new Error('讀不到檔案'))
    r.readAsDataURL(file)
  })
}

async function take(files: FileList | null | undefined) {
  const file = [...(files ?? [])].find(f => props.kind === 'video' ? f.type.startsWith('video/') : (f.type.startsWith('audio/') || f.type.startsWith('video/')))
  if (!file) {
    toast.error(props.kind === 'video' ? '請選影片檔（mp4、mov、webm…）' : '請選聲音檔（wav、mp3、m4a…）或影片檔')
    return
  }
  const max = props.maxMb ?? 120
  if (file.size > max * 1024 * 1024) {
    toast.error(`檔案太大（${(file.size / 1024 / 1024).toFixed(0)} MB），上限 ${max} MB。請先剪短或降低畫質。`)
    return
  }
  try {
    model.value = await read(file)
    name.value = file.name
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
      class="relative flex h-28 w-56 items-center justify-center overflow-hidden rounded-lg border border-dashed transition-colors"
      :class="over ? 'border-primary bg-primary/10' : 'border-foreground/15 bg-background/40'"
      @dragover.prevent="over = true" @dragleave="over = false" @drop.prevent="over = false; take($event.dataTransfer?.files)"
    >
      <template v-if="model">
        <video v-if="kind === 'video'" :src="model" class="size-full object-cover" controls muted playsinline preload="metadata" data-testid="slot-media" />
        <div v-else class="flex w-full flex-col items-center gap-1 px-2">
          <span class="max-w-full truncate text-xs text-muted-foreground">{{ name || '聲音' }}</span>
          <audio :src="model" controls class="h-8 w-full" data-testid="slot-media" />
        </div>
        <button class="absolute right-1 top-1 z-10 rounded-full bg-background/80 p-0.5 text-muted-foreground ring-1 ring-foreground/15 hover:text-foreground" title="移除" data-testid="slot-clear" @click="model = null; name = ''">
          <X class="size-3.5" />
        </button>
      </template>
      <Button v-else variant="ghost" size="sm" data-testid="slot-pick" @click="input?.click()">
        <FileVideo v-if="kind === 'video'" /><FileAudio v-else /> {{ kind === 'video' ? '選影片或拖進來' : '選聲音或拖進來' }}
      </Button>
      <input ref="input" type="file" :accept="accept" class="hidden" data-testid="slot-file" @change="e => { take((e.target as HTMLInputElement).files); (e.target as HTMLInputElement).value = '' }">
    </div>
    <span v-if="hint" class="max-w-56 text-xs text-muted-foreground">{{ hint }}</span>
  </div>
</template>
