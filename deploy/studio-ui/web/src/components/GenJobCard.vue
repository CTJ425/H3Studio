<script setup lang="ts">
import type { GenJob } from '@/api/types'
import { Clapperboard, Copy, Download, FastForward, Film, Loader2, RotateCcw, Square, Trash2, UserRound, Users } from '@lucide/vue'
import { computed, onBeforeUnmount, ref } from 'vue'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogTitle } from '@/components/ui/dialog'
import { Progress } from '@/components/ui/progress'
import { cancelJob, estimateSeconds, removeJob, reuse, useAsImageReference, useAsStoryboardReference, useAsVideoEnd, useAsVideoStart } from '@/gen'
import { cancelRef, REF_MODES, removeRef, reuseRef, useClipForRef } from '@/ref'
import { fmt } from '@/lib/time'

const props = defineProps<{ job: GenJob }>()
const now = ref(Date.now())
const tick = window.setInterval(() => (now.value = Date.now()), 1000)
onBeforeUnmount(() => clearInterval(tick))
const zoom = ref<string | null>(null)

const STATE: Record<string, [string, string]> = {
  queued: ['排隊中', 'secondary'],
  running: ['生成中', 'default'],
  done: ['完成', 'outline'],
  failed: ['失敗', 'destructive'],
  cancelled: ['已停止', 'secondary'],
  interrupted: ['中斷', 'destructive'],
}
const j = computed(() => props.job)
const p = computed(() => j.value.Params as Record<string, unknown>)
const total = computed(() => j.value.Kind === 'image' ? j.value.Count : 1)
const elapsed = computed(() => j.value.Started ? Math.max(0, (now.value - Date.parse(j.value.Started)) / 1000) : 0)
const perOutput = computed(() => estimateSeconds(j.value))
/** Seconds into the output being made now. */
const intoCurrent = computed(() => Math.max(0, elapsed.value - j.value.Durations.reduce((a, b) => a + b, 0)))
const percent = computed(() => {
  if (j.value.State !== 'running')
    return j.value.State === 'done' ? 100 : 0
  if (j.value.Live)
    return Math.round(j.value.Live.percent * 100)
  const est = perOutput.value
  const part = est ? Math.min(0.95, intoCurrent.value / est) : 0
  return Math.round((j.value.Outputs.length + part) / total.value * 100)
})
const status = computed(() => {
  const x = j.value
  if (x.State === 'queued')
    return x.Position > 0 ? `排隊中：前面還有 ${x.Position} 件工作（分鏡、影格也算）` : '等待開始…'
  if (x.State === 'running') {
    const est = perOutput.value
    const which = x.Kind === 'image' ? `第 ${x.Outputs.length + 1}/${x.Count} 張` : `${x.Seconds} 秒影片`
    return `${which} · 已跑 ${fmt(intoCurrent.value)}${est ? ` · 通常約 ${fmt(est)}` : ' · 第一次或剛切換模型會比較久'}`
  }
  if (x.State === 'done')
    return `${x.Kind === 'image' ? `${x.Outputs.length} 張` : `${x.Seconds} 秒`} · 共 ${fmt(x.Durations.reduce((a, b) => a + b, 0))}`
  return x.Error ?? ''
})
const meta = computed(() => {
  const x = p.value
  const parts = [`${x.width}×${x.height}`, `seed ${x.seed ?? -1}`]
  if (j.value.Kind === 'video')
    parts.unshift(`${x.model}`.replace(/\.gguf$/, ''))
  if (j.value.HasImage)
    parts.push(j.value.Kind === 'image' ? '有參考圖' : j.value.HasEndImage ? '首尾畫面' : '有起始畫面')
  if (j.value.Control)
    parts.push(`ControlNet ${({ pose: '只跟動作', canny: '構圖＋動作', inpaint: '框內重畫', inpaint_canny: '框內重畫＋保留動作' } as Record<string, string>)[j.value.Control.type] ?? j.value.Control.type} ×${j.value.Control.strength}`)
  if (j.value.Ref) {
    parts.unshift(REF_MODES.find(m => m.id === j.value.Ref!.mode)?.label ?? j.value.Ref.mode)
    parts.push(`${x.loras ? `${x.loras}`.split(',').length : 0} 個 LoRA · ${x.steps} 步`)
  }
  return parts.join(' · ')
})
const created = computed(() => new Date(j.value.Created).toLocaleString('zh-TW', { month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit' }))
async function copyPrompt() {
  await navigator.clipboard?.writeText(j.value.Prompt).catch(() => {})
}
</script>

<template>
  <div class="rounded-xl border border-foreground/5 bg-card/60 p-3" data-testid="gen-job" :data-state="j.State">
    <div class="flex flex-wrap items-start gap-2">
      <Badge :variant="STATE[j.State]?.[1] as any" data-testid="gen-state">
        <Loader2 v-if="j.State === 'running'" class="animate-spin" />{{ STATE[j.State]?.[0] ?? j.State }}
      </Badge>
      <p class="min-w-0 flex-1 text-sm leading-snug" :title="j.Prompt">
        {{ j.Prompt.length > 160 ? j.Prompt.slice(0, 160) + '…' : j.Prompt }}
      </p>
      <span class="text-xs text-muted-foreground">{{ created }}</span>
    </div>
    <p class="mt-1 text-xs text-muted-foreground">
      {{ meta }}
    </p>
    <div v-if="j.State === 'running' || j.State === 'queued'" class="mt-2 space-y-1">
      <Progress :model-value="percent" class="h-1.5" />
      <p class="text-xs text-muted-foreground" data-testid="gen-status">
        {{ status }}
      </p>
    </div>
    <p v-else class="mt-1 text-xs" :class="j.State === 'done' ? 'text-muted-foreground' : 'text-destructive'" data-testid="gen-status">
      {{ status }}
    </p>

    <div v-if="j.Outputs.length" class="mt-3 grid gap-2" :class="j.Kind === 'image' ? 'grid-cols-2 sm:grid-cols-4' : 'grid-cols-1'">
      <div v-for="(url, i) in j.Outputs" :key="url" class="group relative overflow-hidden rounded-lg border border-foreground/10 bg-black/30" data-testid="gen-output">
        <p v-if="j.Ref?.join && j.Outputs.length > 1" class="border-b border-foreground/5 bg-background/70 px-2 py-1 text-xs text-muted-foreground" data-testid="gen-output-label">
          {{ i === 0 ? '延長的部分' : '原片＋延長（接好的完整版）' }}
        </p>
        <video v-if="j.Kind === 'video'" :key="url" :src="url" controls playsinline preload="metadata" class="max-h-[60vh] w-full" data-testid="gen-video" />
        <button v-else class="block w-full" @click="zoom = url">
          <img :src="url" loading="lazy" alt="" class="aspect-auto w-full object-cover">
        </button>
        <div class="flex flex-wrap gap-1 border-t border-foreground/5 bg-background/70 p-1">
          <Button as="a" :href="url" :download="`h3_${j.ID}_${i + 1}${j.Kind === 'video' ? '.mp4' : '.png'}`" variant="ghost" size="xs" title="下載">
            <Download />
          </Button>
          <template v-if="j.Kind === 'video'">
            <Button variant="ghost" size="xs" title="從這段的最後接著拍（參考生成：影片延長）" data-testid="use-ref-extend" @click="useClipForRef(url, 'extend')">
              <FastForward /> 延長
            </Button>
            <Button variant="ghost" size="xs" title="把這段裡的人換掉（參考生成：影片換角）" data-testid="use-ref-swap" @click="useClipForRef(url, 'swap')">
              <Users /> 換角
            </Button>
          </template>
          <template v-if="j.Kind === 'image'">
            <Button variant="ghost" size="xs" title="當生影片的起始畫面" data-testid="use-video-start" @click="useAsVideoStart(url)">
              <Film /> 起始
            </Button>
            <Button variant="ghost" size="xs" title="當生影片的結束畫面" data-testid="use-video-end" @click="useAsVideoEnd(url)">
              <Film /> 結束
            </Button>
            <Button variant="ghost" size="xs" title="當生圖的參考圖（同一個人）" data-testid="use-image-ref" @click="useAsImageReference(url)">
              <UserRound />
            </Button>
            <Button variant="ghost" size="xs" title="當分鏡的參考照片" data-testid="use-board-ref" @click="useAsStoryboardReference(url)">
              <Clapperboard />
            </Button>
          </template>
        </div>
      </div>
    </div>

    <div class="mt-2 flex flex-wrap gap-1">
      <Button v-if="j.State === 'running' || j.State === 'queued'" variant="destructive" size="xs" data-testid="gen-cancel" @click="j.Ref ? cancelRef(j.ID) : cancelJob(j.Kind, j.ID)">
        <Square /> 停止
      </Button>
      <template v-else>
        <Button variant="ghost" size="xs" data-testid="gen-reuse" @click="j.Ref ? reuseRef(j) : reuse(j)">
          <RotateCcw /> 用這組設定
        </Button>
        <Button variant="ghost" size="xs" @click="copyPrompt">
          <Copy /> 複製提示詞
        </Button>
        <Button variant="ghost" size="xs" class="text-muted-foreground" data-testid="gen-remove" @click="j.Ref ? removeRef(j.ID) : removeJob(j.Kind, j.ID)">
          <Trash2 /> 從清單移除
        </Button>
      </template>
    </div>

    <Dialog :open="!!zoom" @update:open="o => !o && (zoom = null)">
      <DialogContent class="max-w-[95vw] p-2 sm:max-w-5xl">
        <DialogTitle class="sr-only">
          圖片
        </DialogTitle>
        <img v-if="zoom" :src="zoom" alt="" class="max-h-[85vh] w-full rounded object-contain">
      </DialogContent>
    </Dialog>
  </div>
</template>
