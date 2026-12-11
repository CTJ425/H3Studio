<script setup lang="ts">
import { ChevronDown, Film, Loader2, Move, Sparkles } from '@lucide/vue'
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import GenJobCard from '@/components/GenJobCard.vue'
import BoxPicker from '@/components/BoxPicker.vue'
import ImageSlot from '@/components/ImageSlot.vue'
import MediaSlot from '@/components/MediaSlot.vue'
import PresetCombo from '@/components/PresetCombo.vue'
import Segmented from '@/components/Segmented.vue'
import { Button } from '@/components/ui/button'
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/components/ui/collapsible'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Textarea } from '@/components/ui/textarea'
import type { ControlType } from '@/gen'
import { clipSeconds, gen, refreshJobs, size, startVideo, stopPolling } from '@/gen'
import { CLIP_SECONDS, PRESETS, RESOLUTIONS } from '@/lib/presets'

const advanced = ref(false)
const controlOpen = ref(!!gen.video.control)
const CONTROL_TYPES = [
  { id: 'canny', label: '構圖＋動作', hint: '照參考影片的輪廓：構圖、動作、鏡頭都跟著，外觀照提示詞重畫' },
  { id: 'pose', label: '只跟動作', hint: '只照參考影片的人體姿勢：背景、服裝、人物都可以完全換掉（第一次要下載姿勢模型，較慢）' },
  { id: 'inpaint', label: '框內重畫', hint: '只重畫框起來的範圍（照提示詞），框外完全保留原片（實測框外保留 0.93）' },
  { id: 'inpaint_canny', label: '框內重畫＋保留動作', hint: '框內照提示詞重畫，但保留原片的動作和輪廓；框外保留原片' },
]
const controlType = computed({ get: () => gen.video.controlType, set: v => (gen.video.controlType = v as ControlType) })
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
      <Collapsible v-model:open="controlOpen" class="rounded-lg border border-foreground/5 p-3" data-testid="vid-control">
        <CollapsibleTrigger as-child>
          <Button variant="link" size="sm" class="h-6 px-0">
            <Move /> 動作／構圖參考影片（ControlNet，選填）{{ gen.video.control ? '：已放影片' : '' }} <ChevronDown class="transition-transform" :class="controlOpen ? 'rotate-180' : ''" />
          </Button>
        </CollapsibleTrigger>
        <CollapsibleContent class="space-y-3 pt-3">
          <p class="text-xs text-muted-foreground">
            放一段影片，新影片會照它的動作（和構圖）走，外觀、人物、場景照你的提示詞。要「換掉影片裡的人但保留其他一切」請用「參考生成 → 影片換角」。
          </p>
          <div class="flex flex-wrap items-start gap-4">
            <MediaSlot v-model="gen.video.control" v-model:name="gen.video.controlName" kind="video" label="參考影片" :hint="`從第 ${gen.video.controlStart} 秒起取 ${clipSeconds()} 秒`" testid="vid-control-video" />
            <div class="space-y-3">
              <Segmented v-model="controlType" :options="CONTROL_TYPES" testid="vid-control-type" />
              <p class="max-w-md text-xs text-muted-foreground">
                {{ CONTROL_TYPES.find(t => t.id === gen.video.controlType)?.hint }}
              </p>
              <div class="flex flex-wrap items-center gap-2 text-sm">
                <Label for="vid-control-strength">強度</Label>
                <Input id="vid-control-strength" v-model.number="gen.video.controlStrength" type="number" min="0" max="2" step="0.1" class="h-8 w-20" data-testid="vid-control-strength" />
                <Label for="vid-control-start">從第</Label>
                <Input id="vid-control-start" v-model.number="gen.video.controlStart" type="number" min="0" step="0.5" class="h-8 w-20" />
                <span>秒開始</span>
              </div>
              <BoxPicker v-if="gen.video.control && gen.video.controlType.startsWith('inpaint')" v-model="gen.video.controlBox" :src="gen.video.control" :width="dims[0]" :height="dims[1]" testid="vid-control-box" />
            </div>
          </div>
        </CollapsibleContent>
      </Collapsible>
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
