<script setup lang="ts">
import { ChevronDown, Film, Loader2, Sparkles } from '@lucide/vue'
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import GenJobCard from '@/components/GenJobCard.vue'
import ImageSlot from '@/components/ImageSlot.vue'
import PresetCombo from '@/components/PresetCombo.vue'
import Segmented from '@/components/Segmented.vue'
import { Button } from '@/components/ui/button'
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/components/ui/collapsible'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import { clipSeconds, gen, refreshJobs, size, startVideo, stopPolling } from '@/gen'
import { CLIP_SECONDS, PRESETS, RESOLUTIONS } from '@/lib/presets'

const advanced = ref(false)
const presetOptions = PRESETS.map(p => ({ id: p.id, label: p.label, hint: p.title }))
const dims = computed(() => size(gen.video.res))
const mode = computed(() => gen.video.start ? (gen.video.end ? '首尾畫面：從起始畫面動到結束畫面' : '從起始畫面開始動（圖生影片）') : '純文字生影片（T2V）')
onMounted(() => refreshJobs('video'))
onBeforeUnmount(() => stopPolling('video'))

function onKey(e: KeyboardEvent) {
  if (e.key === 'Enter' && (e.ctrlKey || e.metaKey))
    startVideo()
}
</script>

<template>
  <div class="mx-auto flex max-w-5xl flex-col gap-5 px-4 py-6">
    <section class="space-y-4 rounded-xl border border-foreground/5 bg-card/60 p-4">
      <h2 class="flex items-center gap-2 text-lg font-semibold">
        <Film class="size-5 text-primary" /> 生影片（T2V／圖生影片）
      </h2>
      <div class="space-y-1.5">
        <Label for="vid-prompt">提示詞：一個連續動作、鏡頭、聲音（英文效果最好）</Label>
        <Textarea id="vid-prompt" v-model="gen.video.prompt" class="min-h-28" placeholder="A young woman with short black hair in a yellow raincoat closes her umbrella under a convenience store awning at night, then turns to look at the camera. Medium shot, slow dolly in. Rain on the awning, distant traffic." data-testid="vid-prompt" @keydown="onKey" />
      </div>
      <div class="flex flex-wrap gap-4">
        <ImageSlot v-model="gen.video.start" label="起始畫面（選填）" hint="會縮放裁切成影片尺寸" testid="vid-start" />
        <ImageSlot v-model="gen.video.end" label="結束畫面（選填）" :hint="gen.video.start ? '從起始畫面動到這一張' : '要先有起始畫面'" :disabled="!gen.video.start" testid="vid-end" />
        <p class="self-center text-sm text-muted-foreground" data-testid="vid-mode">
          {{ mode }}
        </p>
      </div>
      <div class="flex flex-wrap items-center gap-3">
        <span class="w-10 text-sm text-muted-foreground">模型</span>
        <Segmented v-model="gen.video.preset" :options="presetOptions" testid="vid-presets" />
      </div>
      <PresetCombo class="sm:ml-[3.25rem]" :preset-id="gen.video.preset" :width="dims[0]" :height="dims[1]" />
      <div class="flex flex-wrap items-center gap-3">
        <span class="w-10 text-sm text-muted-foreground">畫面</span>
        <Segmented v-model="gen.video.res" :options="RESOLUTIONS" testid="vid-res" />
      </div>
      <div class="flex flex-wrap items-center gap-3">
        <span class="w-10 text-sm text-muted-foreground">長度</span>
        <Segmented v-model="gen.video.seconds" :options="CLIP_SECONDS" testid="vid-seconds" />
        <Input v-if="gen.video.seconds === 'custom'" v-model.number="gen.video.customSeconds" type="number" min="1" max="20" class="w-24" data-testid="vid-custom-seconds" />
        <span v-if="gen.video.seconds === 'custom'" class="text-xs text-muted-foreground">秒（1～20，實際 {{ clipSeconds() }} 秒）</span>
      </div>
      <Collapsible v-model:open="advanced">
        <CollapsibleTrigger as-child>
          <Button variant="link" size="sm" class="h-6 px-0 text-muted-foreground">
            進階 <ChevronDown class="transition-transform" :class="advanced ? 'rotate-180' : ''" />
          </Button>
        </CollapsibleTrigger>
        <CollapsibleContent class="pt-2">
          <div class="space-y-1">
            <Label for="vid-seed">Seed（-1 = 隨機）</Label>
            <Input id="vid-seed" v-model.number="gen.video.seed" type="number" class="w-32" />
          </div>
        </CollapsibleContent>
      </Collapsible>
      <div class="flex flex-wrap items-center gap-3">
        <Button size="lg" :disabled="gen.starting.video" data-testid="vid-run" @click="startVideo">
          <Loader2 v-if="gen.starting.video" class="animate-spin" /><Sparkles v-else /> 生成 {{ clipSeconds() }} 秒影片
        </Button>
        <span class="text-xs text-muted-foreground">640×352 的 6 秒約 1～1.5 分鐘；剛畫完圖的話要先切換模型，多 2～3 分鐘。</span>
      </div>
    </section>

    <section class="space-y-3" data-testid="vid-jobs">
      <h3 class="text-sm font-medium text-muted-foreground">
        歷史（關掉頁面也會繼續跑）
      </h3>
      <p v-if="gen.loaded.video && !gen.jobs.video.length" class="text-sm text-muted-foreground">
        還沒有生成過影片。
      </p>
      <GenJobCard v-for="j in gen.jobs.video" :key="j.ID" :job="j" />
    </section>
  </div>
</template>
